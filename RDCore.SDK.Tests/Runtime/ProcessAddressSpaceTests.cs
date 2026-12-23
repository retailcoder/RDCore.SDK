using RDCore.SDK.Runtime.Abstract.Execution;
using RDCore.SDK.Runtime.Shared;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RDCore.Tests.Runtime;

/// <summary>
/// The process's address space reads and writes a range of its own memory at its raw address, any range but one at the null address.
/// </summary>
[TestClass]
public sealed unsafe partial class ProcessAddressSpaceTests
{
    private static readonly ISessionAddressSpace Space = ProcessAddressSpace.Instance;

    [TestMethod]
    public void AMappedRead_OfAReadableRange_CopiesItsBytes()
    {
        var buffer = (byte*)NativeMemory.Alloc(16);
        try
        {
            for (var i = 0; i < 16; i++)
            {
                buffer[i] = (byte)(i + 1);
            }

            Span<byte> read = stackalloc byte[5];
            Assert.IsTrue(ProcessAddressSpace.Instance.TryReadMappedRange(new MemoryAddress((nint)buffer) + 3, read));
            CollectionAssert.AreEqual(new byte[] { 4, 5, 6, 7, 8 }, read.ToArray());
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
    }

    [TestMethod]
    public void AMappedRead_OfTheNullAddressIsFalse_ButOfAnEmptyRangeIsTrue()
    {
        Span<byte> read = stackalloc byte[1];

        Assert.IsFalse(ProcessAddressSpace.Instance.TryReadMappedRange(MemoryAddress.Zero, read));
        Assert.IsTrue(ProcessAddressSpace.Instance.TryReadMappedRange(MemoryAddress.Zero, []));
    }

    [TestMethod]
    public void AMappedRead_OfAnUnmappedAddress_IsFalse()
    {
        Span<byte> read = stackalloc byte[4];

        Assert.IsFalse(ProcessAddressSpace.Instance.TryReadMappedRange(new MemoryAddress(1), read));
    }

    [TestMethod]
    public void AMappedRead_ThatRunsIntoAnInaccessiblePage_IsFalse()
    {
        var page = Environment.SystemPageSize;
        var pages = ReadableThenInaccessiblePage(page);
        try
        {
            var lastFour = new MemoryAddress((nint)pages) + (page - 4);
            Span<byte> upToTheEdge = stackalloc byte[4];
            Span<byte> overTheEdge = stackalloc byte[5];

            Assert.IsTrue(ProcessAddressSpace.Instance.TryReadMappedRange(lastFour, upToTheEdge), "the first page is readable to its last byte");
            Assert.IsFalse(ProcessAddressSpace.Instance.TryReadMappedRange(lastFour, overTheEdge));
        }
        finally
        {
            FreePages(pages, page);
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(5)]
    [DataRow(512 * 1024)]
    public void ANativeString_IsFreedOnWindows_AndLeftElsewhere(int length)
    {
        var characters = Marshal.StringToBSTR(new string('x', length));

        var freed = ProcessAddressSpace.Instance.TryFreeString(new MemoryAddress(characters));
        if (!freed)
        {
            Marshal.FreeBSTR(characters);
        }

        Assert.AreEqual(OperatingSystem.IsWindows(), freed);
    }

    // two variables can hold one pointer, copied from one to the other as bytes, and each lets go of it.
    [TestMethod]
    [DoNotParallelize]
    [DataRow(1)]
    [DataRow(5)]
    [DataRow(512 * 1024)]
    public void ANativeStringThisFreed_IsLeftTheSecondTime(int length)
    {
        var characters = Marshal.StringToBSTR(new string('x', length));
        var address = new MemoryAddress(characters);

        var freed = ProcessAddressSpace.Instance.TryFreeString(address);
        var freedAgain = ProcessAddressSpace.Instance.TryFreeString(address);
        if (!freed)
        {
            Marshal.FreeBSTR(characters);
        }

        Assert.AreEqual(OperatingSystem.IsWindows(), freed);
        Assert.IsFalse(freedAgain);
    }

    // the system gives the memory of a large block back at once. Another thread may be given an address of it since, but not all eight.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public void LargeNativeStrings_ThatAreFreed_AreNoLongerInMemory()
    {
        var strings = new nint[8];
        for (var i = 0; i < strings.Length; i++)
        {
            strings[i] = Marshal.StringToBSTR(new string('x', 1024 * 1024));
        }

        foreach (var characters in strings)
        {
            Assert.IsTrue(ProcessAddressSpace.Instance.TryFreeString(new MemoryAddress(characters)));
        }

        Span<byte> read = stackalloc byte[1];
        var gone = 0;
        foreach (var characters in strings)
        {
            gone += ProcessAddressSpace.Instance.TryReadMappedRange(new MemoryAddress(characters), read) ? 0 : 1;
        }

        Assert.AreNotEqual(0, gone);
    }

    // a library with a heap of its own: its strings are its own to free.
    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    [DataRow(64, 200)]
    [DataRow(2048, 200)]
    [DataRow(1 << 20, 8)]
    public void AStringInABlockOfAnotherHeap_IsLeft(int size, int count)
    {
        const uint ZeroMemory = 0x08;
        var heap = HeapCreate(0, 0, 0);
        try
        {
            for (var i = 0; i < count; i++)
            {
                var block = HeapAlloc(heap, ZeroMemory, (nuint)size);
                Assert.IsTrue(block is not null, "no block");
                BuildString(block + sizeof(nint), "hello");

                Assert.IsFalse(ProcessAddressSpace.Instance.TryFreeString(new MemoryAddress((nint)block) + sizeof(nint)), $"block {i}");
            }
        }
        finally
        {
            HeapDestroy(heap);
        }
    }

    [TestMethod]
    public void AnEmptyNativeString_IsLeft()
        => AssertIsLeft("", _ => { });

    [TestMethod]
    [DataRow(-2, DisplayName = "negative")]
    [DataRow(4, DisplayName = "shorter, so that no null character ends it")]
    [DataRow(1 << 20, DisplayName = "longer than its block")]
    public void ANativeString_WhosePrefixIsNotItsLength_IsLeft(int prefix)
        => AssertIsLeft("hello", characters => *(int*)(characters - sizeof(int)) = prefix);

    [TestMethod]
    public void ACountedText_InABlockOfTheNativeHeap_IsLeft()
    {
        // a count as wide as a pointer, then the text: in a 64-bit process, the four bytes before the text are the zeros of the count's upper half.
        const string Text = "hello";
        var block = (byte*)NativeMemory.AllocZeroed(64);
        *(nint*)block = Text.Length;
        Text.CopyTo(new Span<char>(block + sizeof(nint), Text.Length));

        var freed = ProcessAddressSpace.Instance.TryFreeString(new MemoryAddress((nint)block) + sizeof(nint));
        if (!freed)
        {
            NativeMemory.Free(block);
        }

        Assert.IsFalse(freed);
    }

    [TestMethod]
    [DataRow(10, DisplayName = "where no block can start")]
    [DataRow(16, DisplayName = "where a block could start")]
    public void AStringBuiltInsideABlockOfTheNativeHeap_IsLeft(int offset)
    {
        var outer = Marshal.StringToBSTR(new string('x', 64));
        var inside = (byte*)outer + offset;
        BuildString(inside, "hello");

        // nothing is given back when this is wrong: the heap is already corrupted.
        Assert.IsFalse(ProcessAddressSpace.Instance.TryFreeString(new MemoryAddress((nint)inside)));
        Marshal.FreeBSTR(outer);
    }

    [TestMethod]
    public void AStringBuiltInAnArray_IsLeft()
    {
        var array = GC.AllocateArray<byte>(128, pinned: true);
        var alignment = 2 * sizeof(nint);
        var start = (nint)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(array));
        var block = ((start + alignment - 1) / alignment + 1) * alignment;
        BuildString((byte*)block + sizeof(nint), "hello");

        Assert.IsFalse(ProcessAddressSpace.Instance.TryFreeString(new MemoryAddress(block) + sizeof(nint)));
        GC.KeepAlive(array);
    }

    [TestMethod]
    public void AnAddressThatCannotBeRead_IsNotAStringToFree()
    {
        var page = Environment.SystemPageSize;
        var pages = ReadableThenInaccessiblePage(page);
        try
        {
            Assert.IsFalse(ProcessAddressSpace.Instance.TryFreeString(MemoryAddress.Zero), "null");
            Assert.IsFalse(ProcessAddressSpace.Instance.TryFreeString(new MemoryAddress(sizeof(nint))), "the block would start at the null address");
            Assert.IsFalse(ProcessAddressSpace.Instance.TryFreeString(new MemoryAddress((nint)pages) + page + sizeof(nint)), "an inaccessible page");
        }
        finally
        {
            FreePages(pages, page);
        }
    }

    // a native string that native code changed is not freed. The test gives it back with the prefix it had.
    private static void AssertIsLeft(string text, Action<nint> change)
    {
        var characters = Marshal.StringToBSTR(text);
        change(characters);

        var freed = ProcessAddressSpace.Instance.TryFreeString(new MemoryAddress(characters));
        if (!freed)
        {
            *(int*)(characters - sizeof(int)) = text.Length * sizeof(char);
            Marshal.FreeBSTR(characters);
        }

        Assert.IsFalse(freed);
    }

    // the length in bytes, the characters and the null character of a BSTR, in memory that is not one.
    private static void BuildString(byte* characters, string text)
    {
        *(int*)(characters - sizeof(int)) = text.Length * sizeof(char);
        text.CopyTo(new Span<char>(characters, text.Length));
        ((char*)characters)[text.Length] = '\0';
    }

    // two adjacent pages of the process, the second one reserved so that nothing else can be put there, and unreadable.
    private static void* ReadableThenInaccessiblePage(int page)
    {
        if (OperatingSystem.IsWindows())
        {
            const uint Commit = 0x1000, Reserve = 0x2000, NoAccess = 0x01, ReadWrite = 0x04;
            var reserved = VirtualAlloc(null, (nuint)(2 * page), Reserve, NoAccess);
            Assert.IsTrue(reserved is not null && VirtualAlloc(reserved, (nuint)page, Commit, ReadWrite) is not null, "no pages");
            return reserved;
        }

        const int NoProtection = 0, Read = 1, Write = 2, Private = 0x02;
        var anonymous = OperatingSystem.IsMacOS() ? 0x1000 : 0x20;
        var mapped = mmap(null, (nuint)(2 * page), Read | Write, Private | anonymous, -1, 0);
        Assert.IsTrue((nint)mapped != -1 && mprotect((byte*)mapped + page, (nuint)page, NoProtection) == 0, "no pages");
        return mapped;
    }

    private static void FreePages(void* pages, int page)
    {
        if (OperatingSystem.IsWindows())
        {
            const uint Release = 0x8000;
            VirtualFree(pages, 0, Release);
        }
        else
        {
            munmap(pages, (nuint)(2 * page));
        }
    }

    [LibraryImport("kernel32")]
    private static partial nint HeapCreate(uint options, nuint initial, nuint maximum);

    [LibraryImport("kernel32")]
    private static partial byte* HeapAlloc(nint heap, uint flags, nuint size);

    [LibraryImport("kernel32")]
    private static partial int HeapDestroy(nint heap);

    [LibraryImport("kernel32")]
    private static partial void* VirtualAlloc(void* address, nuint size, uint allocationType, uint protect);

    [LibraryImport("kernel32")]
    private static partial int VirtualFree(void* address, nuint size, uint freeType);

    [LibraryImport("libc")]
    private static partial void* mmap(void* address, nuint length, int protection, int flags, int file, nint offset);

    [LibraryImport("libc")]
    private static partial int mprotect(void* address, nuint length, int protection);

    [LibraryImport("libc")]
    private static partial int munmap(void* address, nuint length);

    [TestMethod]
    public void ARange_IsWrittenAndReadAtItsAddress_FromAnyByteOfABuffer()
    {
        var buffer = (byte*)NativeMemory.AllocZeroed(16);
        try
        {
            var at = new MemoryAddress((nint)buffer) + 3;

            Assert.IsTrue(Space.TryWriteRange(at, [1, 2, 3, 4, 5]));
            CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 1, 2, 3, 4, 5, 0 }, new ReadOnlySpan<byte>(buffer, 9).ToArray(), "only the range is written");

            Span<byte> read = stackalloc byte[3];
            Assert.IsTrue(Space.TryReadRange(at + 1, read));
            CollectionAssert.AreEqual(new byte[] { 2, 3, 4 }, read.ToArray());
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
    }

    [TestMethod]
    public void TheNullAddress_IsNeitherReadNorWritten_ButAnEmptyRangeIsAnywhere()
    {
        Span<byte> read = stackalloc byte[1];

        Assert.IsFalse(Space.TryReadRange(MemoryAddress.Zero, read));
        Assert.IsFalse(Space.TryWriteRange(MemoryAddress.Zero, [1]));
        Assert.IsTrue(Space.TryReadRange(MemoryAddress.Zero, []));
        Assert.IsTrue(Space.TryWriteRange(MemoryAddress.Zero, []));
    }
}
