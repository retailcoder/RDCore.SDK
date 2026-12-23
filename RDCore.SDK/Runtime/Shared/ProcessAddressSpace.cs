using RDCore.SDK.Runtime.Abstract.Execution;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RDCore.SDK.Runtime.Shared;

/// <summary>
/// The memory of the process itself, read and written at its raw addresses: the address space of a session whose native calls run in the process.
/// </summary>
/// <remarks>
/// <para>
/// <strong>This reads and writes arbitrary memory of the process.</strong> <see cref="TryReadRange"/> and <see cref="TryWriteRange"/> check nothing but
/// the null address and an address wider than a pointer of the process: a range that is not mapped, or not writable, is read or written as native code
/// would, which can corrupt the process's memory or end the process. The caller answers for the range, as a <c>Declare</c>d procedure given an address
/// does. <see cref="TryReadMappedRange"/> reads a range the caller cannot answer for. A runtime hands this to a session only when it trusts the
/// session's code with the whole process, and to no other.
/// </para>
/// <para>
/// Reads and writes are not synchronized with the code that owns the memory.
/// </para>
/// </remarks>
public sealed unsafe partial class ProcessAddressSpace : ISessionAddressSpace
{
    private ProcessAddressSpace() { }

    /// <summary>
    /// The process's memory: there is one.
    /// </summary>
    public static ProcessAddressSpace Instance { get; } = new();

    /// <inheritdoc/>
    /// <returns><see langword="false"/> when the range is not empty and <paramref name="address"/> is <see cref="MemoryAddress.Zero"/> or does not fit
    /// a pointer of the process (a value above <see cref="int.MaxValue"/> in a 32-bit process). Otherwise <see langword="true"/>, whether the memory
    /// there is valid or not, and always for an empty range.</returns>
    /// <remarks>
    /// A plain copy, with no system call, for a range the caller knows to be readable, such as memory the session owns. A range that is not ends the
    /// process: read one with <see cref="TryReadMappedRange"/>.
    /// </remarks>
    public bool TryReadRange(MemoryAddress address, Span<byte> destination)
    {
        if (destination.IsEmpty)
        {
            return true;
        }

        if (!TryGetPointer(address, out var pointer))
        {
            return false;
        }

        new ReadOnlySpan<byte>(pointer, destination.Length).CopyTo(destination);
        return true;
    }

    /// <summary>
    /// Copies a range of the process's memory when all of it can be read, and answers <see langword="false"/> instead of ending the process when part of
    /// it cannot.
    /// </summary>
    /// <param name="address">The address of the first byte to read.</param>
    /// <param name="destination">Receives the bytes: as many as its length. Its content is unspecified when the result is <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when the whole range was copied, and always for an empty range. <see langword="false"/> when the range is not empty
    /// and <paramref name="address"/> is <see cref="MemoryAddress.Zero"/> or does not fit a pointer of the process, or any byte of the range cannot be
    /// read.</returns>
    /// <remarks>
    /// <para>
    /// For a range the caller cannot answer for, such as an address native code left behind. The operating system does the copy and reports the fault
    /// (<c>ReadProcessMemory</c> on Windows, <c>process_vm_readv</c> on Linux, <c>mach_vm_read_overwrite</c> on macOS), so each call is a system call;
    /// <see cref="TryReadRange"/> is the faster read of a range known to be readable. <see langword="true"/> says the bytes could be read, not that the
    /// address is still owned by whoever gave it.
    /// </para>
    /// <para>
    /// Where the system cannot be asked (another operating system, or a Linux process whose seccomp filter refuses <c>process_vm_readv</c> with
    /// <c>ENOSYS</c> or <c>EPERM</c>), the range is copied as <see cref="TryReadRange"/> does, and one that cannot be read ends the process.
    /// </para>
    /// </remarks>
    public bool TryReadMappedRange(MemoryAddress address, Span<byte> destination)
    {
        if (destination.IsEmpty)
        {
            return true;
        }

        if (!TryGetPointer(address, out var pointer))
        {
            return false;
        }

        fixed (byte* target = destination)
        {
            if (OperatingSystem.IsWindows())
            {
                return Windows.TryCopy(pointer, target, destination.Length);
            }

            if (OperatingSystem.IsMacOS())
            {
                return MacOS.TryCopy(pointer, target, destination.Length);
            }

            if (OperatingSystem.IsLinux() && Linux.TryCopy(pointer, target, destination.Length) is { } copied)
            {
                return copied;
            }
        }

        return TryReadRange(address, destination);
    }

    /// <inheritdoc/>
    /// <returns><see langword="false"/> when the range is not empty and <paramref name="address"/> is <see cref="MemoryAddress.Zero"/> or does not fit
    /// a pointer of the process (a value above <see cref="int.MaxValue"/> in a 32-bit process). Otherwise <see langword="true"/>, whether the memory
    /// there is valid or not, and always for an empty range.</returns>
    public bool TryWriteRange(MemoryAddress address, ReadOnlySpan<byte> source)
    {
        if (source.IsEmpty)
        {
            return true;
        }

        if (!TryGetPointer(address, out var pointer))
        {
            return false;
        }

        source.CopyTo(new Span<byte>(pointer, source.Length));
        return true;
    }

    /// <summary>
    /// Frees a string native code left in the process, a <c>BSTR</c>, when the system can tell that it is one, and otherwise leaves it alone.
    /// </summary>
    /// <param name="characters">The address of the string's first character: what a pointer to a <c>BSTR</c> holds.</param>
    /// <returns><see langword="true"/> when the string was given to <c>SysFreeString</c>: the address is not valid any more. <see langword="false"/>
    /// when nothing was freed.</returns>
    /// <remarks>
    /// <para>
    /// <strong>The caller must own the string:</strong> nothing else uses it or frees it, during the call or after it, and native code has not freed it
    /// already. Freeing a string that is still in use, or one that native code freed, corrupts the process's memory, and this cannot tell: the system keeps
    /// some freed strings to use them again, and one of those looks like any other string. A string that this method freed is left if it is given again, until
    /// the system uses its block for something else.
    /// </para>
    /// <para>
    /// On Windows, a string is freed when a live block of the process's heap starts where the block of a <c>BSTR</c> would, is large enough for the
    /// length written before the first character, and has the null character that ends a <c>BSTR</c> at that length. Anything else is left: a string
    /// built in an array or in the middle of a block, a constant of a library, memory that cannot be read. A block of the process's heap that has the
    /// same content as a <c>BSTR</c> is freed as one, whoever allocated it.
    /// </para>
    /// <para>
    /// An empty string is left too, because its block cannot be told from a block of zeros: a caller that knows an empty string to be a <c>BSTR</c>
    /// frees it with <see cref="Marshal.FreeBSTR"/>. On other operating systems, which have no <c>BSTR</c> of their own, the result is always
    /// <see langword="false"/>.
    /// </para>
    /// <para>
    /// Under a native debugger, the check of an address that is not a string's may stop at a breakpoint of the system's heap.
    /// </para>
    /// </remarks>
    public bool TryFreeString(MemoryAddress characters) =>
        OperatingSystem.IsWindows() && TryGetPointer(characters, out var pointer) && WindowsStrings.TryFree((byte*)pointer);

    // the pointer an address is in the process: none for the null address, or for one wider than a pointer of the process (a 32-bit process).
    internal static bool TryGetPointer(MemoryAddress address, out void* pointer)
    {
        var value = (nint)address.Value;
        pointer = value == address.Value ? (void*)value : null;
        return pointer is not null;
    }

    [SupportedOSPlatform("windows")]
    private static partial class Windows
    {
        // the read of one's own process: it fails, rather than faults, when any byte of the range is inaccessible.
        public static bool TryCopy(void* source, void* destination, int length) =>
            ReadProcessMemory(GetCurrentProcess(), source, destination, (nuint)length, out var read) && read == (nuint)length;

        [LibraryImport("kernel32")]
        private static partial nint GetCurrentProcess();

        [LibraryImport("kernel32")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool ReadProcessMemory(nint process, void* baseAddress, void* buffer, nuint size, out nuint numberOfBytesRead);
    }

    // the strings of oleaut32, which .NET allocates with SysAllocStringLen and frees with SysFreeString.
    [SupportedOSPlatform("windows")]
    private static partial class WindowsStrings
    {
        // where a BSTR's block starts, and the heap it comes from, are not documented: no string is freed unless one of the system's own is recognized.
        private static readonly bool AreRecognized = RecognizesOneOfTheSystem();

        public static bool TryFree(byte* characters)
        {
            if (!AreRecognized || !IsString(characters))
            {
                return false;
            }

            // the system keeps some freed strings as they are, to use their blocks again: without its null character, this one is not taken for a string if
            // it is given again.
            *(characters + *(int*)(characters - sizeof(int))) = byte.MaxValue;
            Marshal.FreeBSTR((nint)characters);
            return true;
        }

        private static bool RecognizesOneOfTheSystem()
        {
            var characters = Marshal.StringToBSTR("BSTR");
            try
            {
                return IsString((byte*)characters);
            }
            finally
            {
                Marshal.FreeBSTR(characters);
            }
        }

        private static bool IsString(byte* characters)
        {
            // the characters are one pointer into the block, their length in the four bytes before them. Blocks are aligned to two pointers.
            var alignment = 2 * sizeof(nint);
            var block = characters - sizeof(nint);
            if ((nuint)block % (nuint)alignment != 0)
            {
                return false;
            }

            // read with the bytes before the block, where the heap keeps its own header: HeapValidate reads it, and is not documented to survive a fault.
            var header = stackalloc byte[alignment + sizeof(nint)];
            if (!Windows.TryCopy(block - alignment, header, alignment + sizeof(nint)))
            {
                return false;
            }

            // no length: the block could be any that starts with zeros.
            var length = *(int*)(header + alignment + sizeof(nint) - sizeof(int));
            if (length <= 0)
            {
                return false;
            }

            // HeapSize is undefined for an address that starts no block, so HeapValidate goes first. It answers the largest size when it fails.
            var heap = GetProcessHeap();
            if (!HeapValidate(heap, 0, block))
            {
                return false;
            }

            var size = HeapSize(heap, 0, block);
            if (size == nuint.MaxValue || size < (nuint)length + (nuint)(sizeof(nint) + sizeof(char)))
            {
                return false;
            }

            // a length in bytes may be odd: the null character is compared byte by byte.
            return characters[length] == 0 && characters[length + 1] == 0;
        }

        [LibraryImport("kernel32")]
        private static partial nint GetProcessHeap();

        [LibraryImport("kernel32")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool HeapValidate(nint heap, uint flags, void* block);

        [LibraryImport("kernel32")]
        private static partial nuint HeapSize(nint heap, uint flags, void* block);
    }

    [SupportedOSPlatform("linux")]
    private static partial class Linux
    {
        private const int EPERM = 1;
        private const int ENOSYS = 38;

        // null when the call is refused altogether, so nothing is known about the range. A short count stopped at an unreadable page.
        public static bool? TryCopy(void* source, void* destination, int length)
        {
            var local = new IOVector { Base = destination, Length = (nuint)length };
            var remote = new IOVector { Base = source, Length = (nuint)length };

            var read = process_vm_readv(Environment.ProcessId, &local, 1, &remote, 1, 0);
            return read < 0 && Marshal.GetLastPInvokeError() is EPERM or ENOSYS ? null : read == length;
        }

        // struct iovec.
        [StructLayout(LayoutKind.Sequential)]
        private struct IOVector
        {
            public void* Base;
            public nuint Length;
        }

        [LibraryImport("libc", SetLastError = true)]
        private static partial nint process_vm_readv(int pid, IOVector* localVectors, nuint localCount, IOVector* remoteVectors, nuint remoteCount, nuint flags);
    }

    [SupportedOSPlatform("macos")]
    private static partial class MacOS
    {
        private const string SystemLibrary = "/usr/lib/libSystem.dylib";
        private const int KERN_SUCCESS = 0;

        // mach_task_self_ is an exported variable holding the task's own port; task_self_trap() would add a reference to it at every call.
        private static readonly uint TaskSelf = *(uint*)NativeLibrary.GetExport(NativeLibrary.Load(SystemLibrary), "mach_task_self_");

        public static bool TryCopy(void* source, void* destination, int length) =>
            mach_vm_read_overwrite(TaskSelf, (ulong)source, (ulong)length, (ulong)destination, out var read) == KERN_SUCCESS && read == (ulong)length;

        [LibraryImport(SystemLibrary)]
        private static partial int mach_vm_read_overwrite(uint targetTask, ulong address, ulong size, ulong data, out ulong outSize);
    }
}
