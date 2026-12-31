using System.Globalization;
using RDCore.SDK.Semantics.Refactoring;

namespace RDCore.SDK.Tests.Semantics;

/// <summary>
/// Why a rename is refused, and what the lenses of an interface's members say, in each language of the user interface.
/// </summary>
[TestClass]
public sealed class RefactoringTitlesTests
{
    [TestMethod]
    public void EveryRefusalOfARename_HasItsOwnText_InEachLanguage()
    {
        foreach (var kind in Enum.GetValues<RenameRefusalKind>())
        {
            var english = RefactoringTitles.RenameRefusal(kind, "Foo", culture: CultureInfo.GetCultureInfo("en"));
            var french = RefactoringTitles.RenameRefusal(kind, "Foo", culture: CultureInfo.GetCultureInfo("fr"));

            Assert.AreNotEqual(kind.ToString(), english, $"{kind} has no English text.");
            Assert.AreNotEqual(english, french, $"{kind} has no French text.");
        }
    }

    // a rename is refused for what the resolver bound, never for what a name looks like: no refusal speaks of a naming convention.
    [TestMethod]
    public void NoRefusalOfARename_SpeaksOfAConvention()
    {
        var conventional = Enum.GetValues<RenameRefusalKind>()
            .SelectMany(kind => new[] { "en", "fr" }.Select(language => RefactoringTitles.RenameRefusal(kind, "Foo", culture: CultureInfo.GetCultureInfo(language))))
            .Where(text => text.Contains("convention", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.IsEmpty(conventional, string.Join(Environment.NewLine, conventional));
    }

    [TestMethod]
    [DataRow("en", "'Class1_Foo' handles an event or implements an interface member: renamed, it would do neither. "
        + "The workspace declares neither the source its name begins with, nor the event or member it is bound to.")]
    [DataRow("fr", "« Class1_Foo » gère un événement ou implémente un membre d'interface : renommé, il ne ferait ni l'un ni l'autre. "
        + "L'espace de travail ne déclare ni la source par laquelle son nom commence, ni l'événement ou le membre auquel il est lié.")]
    public void ABoundHandlerOrImplementation_SaysWhatItIsBoundTo_AndThatTheWorkspaceDeclaresNeitherPart(string language, string expected)
        => Assert.AreEqual(expected, RefactoringTitles.RenameRefusal(RenameRefusalKind.BoundHandlerOrImplementation, "Class1_Foo", culture: CultureInfo.GetCultureInfo(language)));

    [TestMethod]
    [DataRow("en", "'Workbook_Open' is a procedure of a document module whose host is not known: what the host calls it for is not known, and the rename could make that call fail.")]
    [DataRow("fr", "« Workbook_Open » est une procédure d'un module de document dont l'hôte n'est pas connu : ce pour quoi l'hôte l'appelle n'est pas connu, et le renommage pourrait faire échouer cet appel.")]
    public void AProcedureOfADocumentModuleWithAnUnknownHost_SaysThatWhatTheHostCallsItForIsNotKnown(string language, string expected)
        => Assert.AreEqual(expected, RefactoringTitles.RenameRefusal(RenameRefusalKind.UnknownDocumentHost, "Workbook_Open", culture: CultureInfo.GetCultureInfo(language)));

    [TestMethod]
    [DataRow("en", "'Foo' already means Module1.Foo at Module2 4:12: the rename would change what the code refers to.")]
    [DataRow("fr", "« Foo » désigne déjà Module1.Foo à Module2 4:12 : le renommage changerait ce à quoi le code fait référence.")]
    public void ARefusedRename_NamesTheNameWhatElseItMeans_AndWhere(string language, string expected)
        => Assert.AreEqual(expected, RefactoringTitles.RenameRefusal(RenameRefusalKind.Conflict, "Foo", "Module1.Foo", "Module2 4:12", CultureInfo.GetCultureInfo(language)));

    [TestMethod]
    [DataRow("en", "'AModuleNameOfMoreThanThirtyOneCharacters' is too long for the name of a module, which is at most 31 characters long.")]
    [DataRow("fr", "« AModuleNameOfMoreThanThirtyOneCharacters » est trop long pour le nom d'un module, qui compte au plus 31 caractères.")]
    public void AModuleNameTooLong_NamesTheNewName_AndTheMostCharactersAModuleNameHas(string language, string expected)
        => Assert.AreEqual(expected,
            RefactoringTitles.RenameRefusal(RenameRefusalKind.ModuleNameTooLong, "AModuleNameOfMoreThanThirtyOneCharacters", "31", culture: CultureInfo.GetCultureInfo(language)));

    [TestMethod]
    [DataRow("en", "'Text1' is the value of UpDown1.BuddyControl, which may name the control: renaming a control that a property of its form names is not supported yet.")]
    [DataRow("fr", "« Text1 » est la valeur de UpDown1.BuddyControl, qui peut nommer le contrôle : renommer un contrôle que nomme une propriété de son formulaire n'est pas encore pris en charge.")]
    public void AControlNamedByAProperty_NamesTheControl_AndTheProperty(string language, string expected)
        => Assert.AreEqual(expected,
            RefactoringTitles.RenameRefusal(RenameRefusalKind.ControlNamedByProperty, "Text1", "UpDown1.BuddyControl", culture: CultureInfo.GetCultureInfo(language)));

    [TestMethod]
    [DataRow("en", "'OkButton' cannot be renamed in its form's .frx file: the reason.")]
    [DataRow("fr", "« OkButton » ne peut être renommé dans le fichier .frx de son formulaire : the reason.")]
    public void AUserFormControlTheWriterDoesNotRename_NamesTheControl_AndTheWritersReason(string language, string expected)
        => Assert.AreEqual(expected,
            RefactoringTitles.RenameRefusal(RenameRefusalKind.UserFormControlNotWritten, "OkButton", "the reason.", culture: CultureInfo.GetCultureInfo(language)));

    [TestMethod]
    [DataRow("en", "'Text1' is a control of a form whose file Board.xaml cannot be read as it is now: the control is not renamed. "
        + "Correct the file, then rename the control.")]
    [DataRow("fr", "« Text1 » est un contrôle d'un formulaire dont le fichier Board.xaml est illisible dans son état actuel : "
        + "le contrôle n'est pas renommé. Corrigez le fichier, puis renommez le contrôle.")]
    public void AControlOfADocumentThatCannotBeRead_NamesTheControl_AndTheDocument(string language, string expected)
        => Assert.AreEqual(expected,
            RefactoringTitles.RenameRefusal(RenameRefusalKind.FormDocumentNotRead, "Text1", "Board.xaml", culture: CultureInfo.GetCultureInfo(language)));

    [TestMethod]
    [DataRow("en", 0, "0 implementations")]
    [DataRow("en", 1, "1 implementation")]
    [DataRow("en", 3, "3 implementations")]
    [DataRow("fr", 0, "0 implémentation")]
    [DataRow("fr", 1, "1 implémentation")]
    [DataRow("fr", 3, "3 implémentations")]
    public void TheLensOfAnInterfaceMember_CountsItsImplementations_AsEachLanguageCountsThem(string language, int count, string expected)
        => Assert.AreEqual(expected, RefactoringTitles.Implementations(count, CultureInfo.GetCultureInfo(language)));

    [TestMethod]
    [DataRow("en", "implements IShape.Area")]
    [DataRow("fr", "implémente IShape.Area")]
    public void TheLensOfAnImplementation_NamesTheInterfaceAndTheMemberItImplements(string language, string expected)
        => Assert.AreEqual(expected, RefactoringTitles.Implements("IShape", "Area", CultureInfo.GetCultureInfo(language)));

    [TestMethod]
    [DataRow("en", "handles CommandButton.Click")]
    [DataRow("fr", "gère CommandButton.Click")]
    public void TheLensOfAHandler_NamesTheClassAndTheEventItHandles(string language, string expected)
        => Assert.AreEqual(expected, RefactoringTitles.Handles("CommandButton", "Click", CultureInfo.GetCultureInfo(language)));

    // a string may give a name to Controls or be compared with it, so no text says the symbol is called there.
    [TestMethod]
    [DataRow("en", "Named in a string", "What a string says is only known when the code runs. If the string is left as it is, the code may no longer find 'Foo'.",
        "'Foo' is named in a string, at Main 5:17. Rename it there too?", "'Foo' is named in 2 strings, the first at Main 5:17. Rename it there too?")]
    [DataRow("fr", "Nommé dans une chaîne", "Ce que dit une chaîne n'est connu qu'à l'exécution. Si la chaîne reste telle quelle, le code pourrait ne plus trouver « Foo ».",
        "« Foo » est nommé dans une chaîne, à Main 5:17. Le renommer là aussi?", "« Foo » est nommé dans 2 chaînes, la première à Main 5:17. Le renommer là aussi?")]
    public void ARenameOfAStringThatNamesTheSymbol_SaysItIsNamedThere(string language, string label, string description, string one, string many)
    {
        var culture = CultureInfo.GetCultureInfo(language);

        Assert.AreEqual(label, RefactoringTitles.RenameInStringLabel(culture));
        Assert.AreEqual(description, RefactoringTitles.RenameInStringDescription("Foo", culture));
        Assert.AreEqual(one, RefactoringTitles.RenameInStringQuestion("Foo", 1, "Main 5:17", culture));
        Assert.AreEqual(many, RefactoringTitles.RenameInStringQuestion("Foo", 2, "Main 5:17", culture));
    }

    // no article is written before the name of the class: which one it takes depends on the name.
    [TestMethod]
    [DataRow("en", true, "Late-bound: OrderForm is among the object's known types",
        "The known types of the object include OrderForm. Which member a late-bound access calls is only known when the code runs. An access left as it is no longer finds 'Foo'.",
        "'Foo' is accessed late-bound on an object whose known types include OrderForm, at Main 5:17. Rename it there too?",
        "'Foo' is accessed late-bound on objects whose known types include OrderForm, in 2 places, the first at Main 5:17. Rename it there too?")]
    [DataRow("en", false, "Late-bound: the object may be of type OrderForm",
        "Which member a late-bound access calls is only known when the code runs. An access left as it is no longer finds the member when the object is of the class of 'Foo'.",
        "'Foo' may be accessed late-bound on an object that may be of type OrderForm, at Main 5:17. Rename it there too?",
        "'Foo' may be accessed late-bound on objects that may be of type OrderForm, in 2 places, the first at Main 5:17. Rename it there too?")]
    [DataRow("fr", true, "Liaison tardive : OrderForm est parmi les types connus de l'objet",
        "Les types connus de l'objet comprennent OrderForm. Le membre qu'appelle un accès en liaison tardive n'est connu qu'à l'exécution. Un accès laissé tel quel ne trouve plus « Foo ».",
        "On accède à « Foo » en liaison tardive sur un objet dont les types connus comprennent OrderForm, à Main 5:17. Le renommer là aussi?",
        "On accède à « Foo » en liaison tardive sur des objets dont les types connus comprennent OrderForm, à 2 endroits, le premier à Main 5:17. Le renommer là aussi?")]
    [DataRow("fr", false, "Liaison tardive : l'objet peut être de type OrderForm",
        "Le membre qu'appelle un accès en liaison tardive n'est connu qu'à l'exécution. Un accès laissé tel quel ne trouve plus le membre quand l'objet est de la classe de « Foo ».",
        "On accède peut-être à « Foo » en liaison tardive sur un objet qui peut être de type OrderForm, à Main 5:17. Le renommer là aussi?",
        "On accède peut-être à « Foo » en liaison tardive sur des objets qui peuvent être de type OrderForm, à 2 endroits, le premier à Main 5:17. Le renommer là aussi?")]
    public void ARenameOfALateBoundAccess_SaysWhatIsKnownOfTheObject(string language, bool isBacked, string label, string description, string one, string many)
    {
        var culture = CultureInfo.GetCultureInfo(language);

        Assert.AreEqual(label, RefactoringTitles.RenameLateBoundLabel("OrderForm", isBacked, culture));
        Assert.AreEqual(description, RefactoringTitles.RenameLateBoundDescription("Foo", "OrderForm", isBacked, culture));
        Assert.AreEqual(one, RefactoringTitles.RenameLateBoundQuestion("Foo", "OrderForm", isBacked, 1, "Main 5:17", culture));
        Assert.AreEqual(many, RefactoringTitles.RenameLateBoundQuestion("Foo", "OrderForm", isBacked, 2, "Main 5:17", culture));
    }

    [TestMethod]
    [DataRow("en", "Makes an event handler",
        "An event handler is known by its name. After the rename, a procedure that handles no event now would handle one.",
        "After the rename, 'Title_Click' at Form1 4:12 becomes an event handler. Rename anyway?",
        "After the rename, 2 procedures become event handlers, the first 'Title_Click' at Form1 4:12. Rename anyway?",
        "Rename anyway", "Don't rename")]
    [DataRow("fr", "Crée un gestionnaire d'événement",
        "Un gestionnaire d'événement se reconnaît à son nom. Après le renommage, une procédure qui ne gère aucun événement en gérerait un.",
        "Après le renommage, « Title_Click », à Form1 4:12, devient un gestionnaire d'événement. Renommer quand même?",
        "Après le renommage, 2 procédures deviennent des gestionnaires d'événement, la première « Title_Click » à Form1 4:12. Renommer quand même?",
        "Renommer quand même", "Ne pas renommer")]
    public void ARenameThatMakesAHandler_IsAskedAbout_InEachLanguage(string language, string label, string description, string one, string many, string rename, string cancel)
    {
        var culture = CultureInfo.GetCultureInfo(language);

        Assert.AreEqual(label, RefactoringTitles.RenameMakesHandlerLabel(culture));
        Assert.AreEqual(description, RefactoringTitles.RenameMakesHandlerDescription(culture));
        Assert.AreEqual(one, RefactoringTitles.RenameMakesHandlerQuestion("Title_Click", 1, "Form1 4:12", culture));
        Assert.AreEqual(many, RefactoringTitles.RenameMakesHandlerQuestion("Title_Click", 2, "Form1 4:12", culture));
        Assert.AreEqual(rename, RefactoringTitles.RenameMakesHandlerRename(culture));
        Assert.AreEqual(cancel, RefactoringTitles.RenameMakesHandlerCancel(culture));
    }
}
