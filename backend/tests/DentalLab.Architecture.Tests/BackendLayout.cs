using System.Reflection;
using System.Xml.Linq;

namespace DentalLab.Architecture.Tests;

/// <summary>Locates the backend folder and reads the source project files.</summary>
internal static class BackendLayout
{
    public const string SolutionFileName = "DentalLab.sln";

    public static string BackendRoot { get; } = FindBackendRoot();

    public static string SourceRoot => Path.Combine(BackendRoot, "src");

    public static ProjectFile ReadProject(string projectName)
    {
        var path = Path.Combine(SourceRoot, projectName, projectName + ".csproj");
        var document = XDocument.Load(path);
        var root = document.Root ?? throw new InvalidOperationException($"'{path}' has no root element.");

        return new ProjectFile(
            Sdk: (string?)root.Attribute("Sdk") ?? string.Empty,
            ProjectReferences: Includes(root, "ProjectReference")
                .Select(include => Path.GetFileNameWithoutExtension(include.Replace('\\', '/').Split('/')[^1]))
                .ToList(),
            PackageReferences: Includes(root, "PackageReference").ToList(),
            FrameworkReferences: Includes(root, "FrameworkReference").ToList(),
            PropertyNames: root.Elements("PropertyGroup").Elements().Select(e => e.Name.LocalName).ToList());
    }

    private static IEnumerable<string> Includes(XElement root, string itemName) =>
        root.Descendants(itemName)
            .Select(item => (string?)item.Attribute("Include"))
            .OfType<string>();

    private static string FindBackendRoot()
    {
        // Recorded at build time (see the .csproj), so it works for any output location.
        var recorded = typeof(BackendLayout).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "BackendRoot")?.Value;
        if (recorded is not null && File.Exists(Path.Combine(recorded, SolutionFileName)))
        {
            return recorded;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"'{SolutionFileName}' was not found above '{AppContext.BaseDirectory}'.");
    }
}

/// <summary>The parts of a .csproj file the architecture tests inspect.</summary>
internal sealed record ProjectFile(
    string Sdk,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<string> PackageReferences,
    IReadOnlyList<string> FrameworkReferences,
    IReadOnlyList<string> PropertyNames);
