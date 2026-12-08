using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using NUnit.Framework;

namespace UnityDataTools.UnityDataTool.Tests;

#pragma warning disable NUnit2005, NUnit2006

// Tests the import of a version 3 ContentLayout.json (Unity 6.7) into the content_layout* tables.
// Version 3 writes stable ids as identity hashes and flags the built-in entry with IsBuiltIn; from
// version 4 both come from the "cfid-" source tuple instead (see AnalyzeContentLayoutTests). Runs
// against the archived v3 layout of the LeadingEdge reference build in
// TestCommon/Data/ContentLayoutVersions/v3 (its build content is not archived, so this is a
// layout-only analyze). The fixture is frozen, so exact values are asserted.
public class AnalyzeContentLayoutV3Tests
{
    private string m_TestOutputFolder;
    private string m_ContentLayoutPath;

    [OneTimeSetUp]
    public void OneTimeSetup()
    {
        m_TestOutputFolder = Path.Combine(TestContext.CurrentContext.TestDirectory, "content_layout_v3_test_folder");
        m_ContentLayoutPath = Path.Combine(TestContext.CurrentContext.TestDirectory,
            "Data", "ContentLayoutVersions", "v3", "ContentLayout.json");
        Directory.CreateDirectory(m_TestOutputFolder);
        Directory.SetCurrentDirectory(m_TestOutputFolder);
    }

    [TearDown]
    public void Teardown()
    {
        SqliteConnection.ClearAllPools();
        var outputFolder = new DirectoryInfo(m_TestOutputFolder);
        outputFolder.EnumerateFiles().ToList().ForEach(f => f.Delete());
        outputFolder.EnumerateDirectories().ToList().ForEach(d => d.Delete(true));
    }

    [Test]
    public async Task Analyze_V3ContentLayout_ImportsLayoutTables()
    {
        var databasePath = SQLTestHelper.GetDatabasePath(m_TestOutputFolder);

        Assert.AreEqual(0, await Program.Main(new string[] { "analyze", m_ContentLayoutPath, "-o", databasePath }));
        using var db = SQLTestHelper.OpenDatabase(databasePath);

        SQLTestHelper.AssertQueryInt(db, "SELECT version FROM content_layout", 3,
            "the layout schema version should be recorded");
        SQLTestHelper.AssertQueryString(db, "SELECT build_manifest_hash FROM content_layout",
            "03a009bd0d08304bd3d93bf8105bf7a9", "the BuildManifestHash should be recorded");

        SQLTestHelper.AssertQueryInt(db, "SELECT COUNT(*) FROM content_layout_serialized_files", 17,
            "one row per SerializedFiles entry");
        SQLTestHelper.AssertQueryInt(db, "SELECT COUNT(*) FROM content_layout_source_assets", 20,
            "one row per source asset per file");
        SQLTestHelper.AssertQueryInt(db, "SELECT COUNT(*) FROM content_layout_loadable_objects", 3,
            "one row per LoadableObjectIds entry");
        SQLTestHelper.AssertQueryInt(db, "SELECT COUNT(*) FROM content_layout_binary_artifacts", 23,
            "one row per BinaryArtifacts entry");

        // The built-in entry is flagged by IsBuiltIn and uses its resource path as the stable id.
        SQLTestHelper.AssertQueryString(db,
            "SELECT stable_id FROM content_layout_serialized_files WHERE is_builtin = 1",
            "Library/unity default resources", "the single built-in entry keeps its path as the stable id");
        SQLTestHelper.AssertQueryString(db,
            "SELECT filename FROM content_layout_serialized_files_view WHERE is_builtin = 1",
            "Library/unity default resources", "built-in entries show their path as the filename");

        // Other entries carry the bare identity hash. ContentDirectoryRoot is file 13.
        SQLTestHelper.AssertQueryString(db,
            "SELECT stable_id FROM content_layout_serialized_files WHERE file_index = 13",
            "52b43dad178849b42ac753005736e7bb", "stable id of the ContentDirectoryRoot file");
        SQLTestHelper.AssertQueryString(db,
            "SELECT filename FROM content_layout_serialized_files_view WHERE file_index = 13",
            "607f3fe8fb722f11bbf24885f3e3ae6c.cf", "filenames are derived from the linked artifact");
        SQLTestHelper.AssertQueryString(db,
            @"SELECT GROUP_CONCAT(dependency_index) FROM (
                SELECT dependency_index FROM content_layout_serialized_file_dependencies
                WHERE serialized_file_index = 13 ORDER BY position)",
            "4,5,2,12,3,7", "dependency order must match the json array order");

        // Version 3 has no StoreUncompressed, and the build compressed every artifact.
        SQLTestHelper.AssertQueryInt(db,
            "SELECT COUNT(*) FROM content_layout_binary_artifacts WHERE store_uncompressed != 0", 0,
            "store_uncompressed is 0 for every artifact of an older layout");
    }
}
