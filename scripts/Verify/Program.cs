using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;

const string Id = "Avatcado.AspNetCore";
const string Version = "0.1.0";

static void Require(bool ok, string description)
{
    if (!ok) throw new InvalidDataException(description);
}

static void CheckTests(string path, string framework)
{
    var suite = XDocument.Load(path);
    var cases = suite.Descendants("test").ToArray();
    var assembly = suite.Root?.Elements("assembly").SingleOrDefault();
    var operations = cases.Where(test => (string?)test.Attribute("method") == "ExpectedRequestAndTypedResponse").ToArray();
    Require((string?)assembly?.Attribute("target-framework") == ".NETCoreApp,Version=v" + framework
        && (string?)assembly?.Attribute("passed") == cases.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
        && cases.Length >= 149 && cases.All(test => (string?)test.Attribute("result") == "Pass")
        && operations.Length == 53 && operations.Select(test => (string?)test.Attribute("name"))
            .Where(name => !string.IsNullOrEmpty(name)).Distinct(StringComparer.Ordinal).Count() == 53
        && cases.Count(test => (string?)test.Attribute("method") == "AllCallbacksAndMutations") == 1
        && !suite.Descendants("error").Any(), "The mandatory tests did not all run successfully.");
}

static void CheckPackage(string path)
{
    using var archive = ZipFile.OpenRead(path);
    var expected = new HashSet<string>(StringComparer.Ordinal)
    {
        "_rels/.rels", "[Content_Types].xml", $"{Id}.nuspec", "LICENSE", "README.md", "icon.png",
        $"lib/net10.0/{Id}.dll", $"lib/net10.0/{Id}.xml",
        "package/services/metadata/core-properties/nuget.psmdcp"
    };
    Require(archive.Entries.Count == expected.Count && expected.SetEquals(archive.Entries.Select(item => item.FullName)),
        "Unexpected or missing package files.");
    using (var icon = archive.GetEntry("icon.png")!.Open())
        Require(Convert.ToHexStringLower(SHA256.HashData(icon)) == "f06180c7342c66525bf090178cec267b57d0e5047a5ff6d30a336f899a7b24c6",
            "The embedded icon differs from the approved Avatcado logo.");
    foreach (var name in new[] { "README.md", "LICENSE", $"lib/net10.0/{Id}.dll", $"lib/net10.0/{Id}.xml" })
    {
        var local = name.StartsWith("lib/", StringComparison.Ordinal)
            ? Path.Combine("src", Id, "bin", "Release", "net10.0", Path.GetFileName(name)) : name;
        using var entry = archive.GetEntry(name)!.Open();
        using var source = File.OpenRead(local);
        Require(SHA256.HashData(entry).SequenceEqual(SHA256.HashData(source)), "The artifact differs from reviewed inputs.");
    }

    using var spec = archive.GetEntry($"{Id}.nuspec")!.Open();
    var root = XDocument.Load(spec).Root!;
    var ns = root.Name.Namespace;
    var metadata = root.Element(ns + "metadata")!;
    var dependency = metadata.Descendants(ns + "dependency").Single();
    Require(metadata.Element(ns + "id")!.Value == Id && metadata.Element(ns + "version")!.Value == Version
        && metadata.Element(ns + "license")!.Value == "MIT" && metadata.Element(ns + "readme")!.Value == "README.md"
        && metadata.Elements(ns + "icon").Select(icon => icon.Value).SequenceEqual(["icon.png"])
        && !metadata.Elements(ns + "iconUrl").Any()
        && metadata.Element(ns + "authors")?.Value == "Remco de Jongh"
        && (string?)dependency.Attribute("id") == "Avatcado"
        && (string?)dependency.Attribute("version") == "[0.1.0, 0.2.0)"
        && (string?)metadata.Descendants(ns + "frameworkReference").Single().Attribute("name") == "Microsoft.AspNetCore.App", "Package metadata mismatch.");
    using var docs = archive.GetEntry($"lib/net10.0/{Id}.xml")!.Open();
    var members = XDocument.Load(docs).Descendants("member").ToArray();
    Require(members.Length >= 47 && members.All(member => member.Element("summary") is not null || member.Element("inheritdoc") is not null),
        "The XML API documentation is incomplete.");
}

if (args is not [var file, var scratch, var test10, var test11]) return 2;
Require(Path.GetFileName(file) == $"{Id}.{Version}.nupkg", "Wrong NuGet package name.");
CheckTests(test10, "10.0");
CheckTests(test11, "11.0");
CheckPackage(file);

void RejectMutation(string name, Action<ZipArchive> mutate)
{
    var badPackage = Path.Combine(scratch, name + ".nupkg");
    File.Copy(file, badPackage);
    using (var zip = ZipFile.Open(badPackage, ZipArchiveMode.Update))
        mutate(zip);
    try
    {
        CheckPackage(badPackage);
        throw new InvalidOperationException("The broken package passed verification.");
    }
    catch (InvalidDataException) { }
}

RejectMutation("incomplete", zip => zip.GetEntry($"lib/net10.0/{Id}.dll")!.Delete());
RejectMutation("changed-icon", zip =>
{
    using var icon = zip.GetEntry("icon.png")!.Open();
    icon.WriteByte(0);
});
RejectMutation("wrong-icon-path", zip =>
{
    using var spec = zip.GetEntry($"{Id}.nuspec")!.Open();
    var document = XDocument.Load(spec);
    document.Descendants(document.Root!.Name.Namespace + "icon").Single().Value = "missing.png";
    spec.SetLength(0);
    document.Save(spec);
});

var incomplete = XDocument.Load(test10);
incomplete.Descendants("test").First().SetAttributeValue("result", "Skip");
var badTests = Path.Combine(scratch, "skipped.xml");
incomplete.Save(badTests);
try
{
    CheckTests(badTests, "10.0");
    throw new InvalidOperationException("A skipped test passed verification.");
}
catch (InvalidDataException) { }

var duplicate = XDocument.Load(test10);
var operations = duplicate.Descendants("test")
    .Where(test => (string?)test.Attribute("method") == "ExpectedRequestAndTypedResponse").ToArray();
operations[0].SetAttributeValue("name", operations[1].Attribute("name")!.Value);
duplicate.Save(badTests);
try
{
    CheckTests(badTests, "10.0");
    throw new InvalidOperationException("A duplicate case replaced a mandatory operation.");
}
catch (InvalidDataException) { }
try
{
    CheckTests(test10, "11.0");
    throw new InvalidOperationException("One runtime report was accepted for both frameworks.");
}
catch (InvalidDataException) { }

Console.WriteLine("Verified NuGet contents, documentation, both runtimes and failure controls.");
return 0;
