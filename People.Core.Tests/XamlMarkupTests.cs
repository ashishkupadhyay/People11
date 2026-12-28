using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace People.Core.Tests;

/// <summary>
/// People's XAML, read as text: two mistakes the compiler lets through and WinUI reports only at run
/// time, and for an <c>x:Load</c> element not even then. FindName just gives nothing. Both made the send
/// panel fail to load in the d8 retest (2026-12-27): drop and paste crashed, the picker did nothing. The
/// 695 tests then only tested the composer, never the panel's XAML.
/// </summary>
[TestClass]
public sealed partial class XamlMarkupTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly DirectoryInfo Repo = FindRepo();
    private static readonly string AppFolder = Path.Combine(Repo.FullName, "People");
    private static readonly IReadOnlyList<(string Name, XDocument Xaml)> Files = ReadXaml();

    /// <summary>
    /// The XAML compiler writes no setter for an internal class's attached properties, so a value written
    /// as text (<c>helpers:EnginePicture.DecodeWidth="-1600"</c>) throws at load. x:Bind compiles to a
    /// direct call and works, which hid it everywhere else.
    /// </summary>
    [TestMethod]
    public void OwnAttachedPropertiesInXamlBelongToPublicClasses()
    {
        var sources = Directory.EnumerateFiles(AppFolder, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path)).Select(File.ReadAllText).ToList();
        var wrong = new SortedSet<string>();
        foreach (var (name, xaml) in Files)
        {
            foreach (var attribute in xaml.Descendants().Attributes())
            {
                if (!attribute.Name.NamespaceName.StartsWith("using:People", StringComparison.Ordinal)) continue;
                var type = attribute.Name.LocalName.Split('.')[0];
                var declared = sources.Select(source => Regex.Match(source, $@"^\s*(?<access>public|internal)?[\w ]*\bclass {type}\b", RegexOptions.Multiline))
                    .FirstOrDefault(match => match.Success);
                if (declared is null) wrong.Add($"{name}: {type} not found");
                else if (declared.Groups["access"].Value != "public") wrong.Add($"{name}: {type}.{attribute.Name.LocalName.Split('.')[1]} is on a class that isn't public");
            }
        }
        Assert.IsEmpty(wrong, string.Join(Environment.NewLine, wrong));
    }

    /// <summary>
    /// A page's or control's own XAML is made from its own resources, the dictionaries it merges and
    /// App.xaml's. Never from the resources of the page it sits in. The send panel used two brushes that
    /// only the chat's bubble dictionary has. Only People's own keys are checked: Fluent's are always there.
    /// </summary>
    [TestMethod]
    public void PagesAndControlsReachEveryOwnResourceTheyUse()
    {
        var byClass = Files.Where(file => file.Xaml.Root!.Attribute(X + "Class") is not null)
            .ToDictionary(file => file.Xaml.Root!.Attribute(X + "Class")!.Value, file => file.Xaml);
        var byPath = Files.ToDictionary(file => file.Name.Replace('\\', '/'), file => file.Xaml, StringComparer.OrdinalIgnoreCase);
        var own = Files.SelectMany(file => file.Xaml.Descendants().Attributes(X + "Key")).Select(key => key.Value).ToHashSet();
        var app = Reachable(byPath["App.xaml"], byClass, byPath);
        var wrong = new SortedSet<string>();
        foreach (var (name, xaml) in Files)
        {
            if (xaml.Root!.Name.LocalName is "ResourceDictionary" or "Application") continue;
            var keys = new HashSet<string>(app);
            keys.UnionWith(Reachable(xaml, byClass, byPath));
            foreach (var used in xaml.Descendants().Attributes().SelectMany(attribute => ResourceReference().Matches(attribute.Value)))
            {
                var key = used.Groups["key"].Value;
                if (own.Contains(key) && !keys.Contains(key)) wrong.Add($"{name}: {key}");
            }
        }
        Assert.IsEmpty(wrong, "Not in the file, what it merges or App.xaml:" + Environment.NewLine + string.Join(Environment.NewLine, wrong));
    }

    /// <summary>The keys a file defines, with those of every dictionary it merges, in turn.</summary>
    private static HashSet<string> Reachable(XDocument xaml, Dictionary<string, XDocument> byClass, Dictionary<string, XDocument> byPath)
    {
        var keys = new HashSet<string>();
        var seen = new HashSet<XDocument>();
        void Add(XDocument file)
        {
            if (!seen.Add(file)) return;
            keys.UnionWith(file.Descendants().Attributes(X + "Key").Select(key => key.Value));
            foreach (var merged in file.Descendants().Where(element => element.Name.LocalName == "ResourceDictionary.MergedDictionaries").SelectMany(element => element.Elements()))
            {
                if (merged.Attribute("Source")?.Value is { } source)
                {
                    var path = source.Replace("ms-appx:///", string.Empty, StringComparison.OrdinalIgnoreCase).TrimStart('/');
                    if (byPath.TryGetValue(path, out var dictionary)) Add(dictionary);
                }
                else if (merged.Name.NamespaceName.StartsWith("using:", StringComparison.Ordinal)
                         && byClass.TryGetValue(merged.Name.NamespaceName["using:".Length..] + "." + merged.Name.LocalName, out var dictionary))
                {
                    Add(dictionary);
                }
            }
        }
        Add(xaml);
        return keys;
    }

    private static List<(string, XDocument)> ReadXaml() =>
        Directory.EnumerateFiles(AppFolder, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .Select(path => (Path.GetRelativePath(AppFolder, path), XDocument.Load(path)))
            .ToList();

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\{(?:ThemeResource|StaticResource)\s+(?:ResourceKey=)?(?<key>[\w.]+)\s*\}")]
    private static partial Regex ResourceReference();

    private static DirectoryInfo FindRepo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "People.slnx"))) return dir;
        }
        throw new DirectoryNotFoundException("People.slnx not found above the test folder.");
    }
}
