namespace Mimi.Core.Protocol;

/// <summary>The file a code block of a message is saved as, from the language its fence names.</summary>
public static class CodeFileNames
{
    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["html"] = ".html", ["htm"] = ".html", ["css"] = ".css", ["javascript"] = ".js", ["js"] = ".js", ["jsx"] = ".jsx", ["typescript"] = ".ts",
        ["ts"] = ".ts", ["tsx"] = ".tsx", ["json"] = ".json", ["python"] = ".py", ["py"] = ".py", ["csharp"] = ".cs", ["cs"] = ".cs", ["c#"] = ".cs",
        ["java"] = ".java", ["kotlin"] = ".kt", ["swift"] = ".swift", ["c"] = ".c", ["cpp"] = ".cpp", ["c++"] = ".cpp", ["go"] = ".go", ["rust"] = ".rs",
        ["php"] = ".php", ["ruby"] = ".rb", ["sql"] = ".sql", ["xml"] = ".xml", ["svg"] = ".svg", ["yaml"] = ".yaml", ["yml"] = ".yaml", ["toml"] = ".toml",
        ["markdown"] = ".md", ["md"] = ".md", ["bash"] = ".sh", ["sh"] = ".sh", ["shell"] = ".sh", ["powershell"] = ".ps1", ["ps1"] = ".ps1", ["csv"] = ".csv",
    };

    public static string Extension(string language) => Extensions.GetValueOrDefault(language, ".txt");
}
