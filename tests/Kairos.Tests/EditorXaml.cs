namespace Kairos.Tests;

/// <summary>The editor's XAML: the page, its section templates and their styles. The rules on that XAML read every one.</summary>
static class EditorXaml
{
    internal static IReadOnlyList<string> Files() => Directory.GetFiles(EditorLayoutTests.SourceFile("Ui", "Edit"), "Editor*.xaml");
}
