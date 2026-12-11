using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using UnityDataTools.BinaryFormat;

namespace UnityDataTools.UnityDataTool.Tests;

#pragma warning disable NUnit2005, NUnit2006

// A run that analyzed nothing must fail through both signals a caller can look at: a non-zero exit
// code, and the absence of the output database (issue #115). A run that analyzed something still
// succeeds, even when other files in the same input failed.
public class AnalyzeExitCodeTests
{
    private const string NothingAnalyzedMessage = "no files were successfully analyzed";

    private string m_TestOutputFolder;
    private string m_AssetBundlePath;
    private string m_NoTypeTreeBundle;

    [OneTimeSetUp]
    public void OneTimeSetup()
    {
        m_TestOutputFolder = Path.Combine(TestContext.CurrentContext.TestDirectory, "exitcode_test_folder");
        m_AssetBundlePath = Path.Combine(TestContext.CurrentContext.TestDirectory,
            "Data", "AssetBundles", "2019.4.0f1", "scenes");
        m_NoTypeTreeBundle = Path.Combine(TestContext.CurrentContext.TestDirectory,
            "Data", "AssetBundleTypeTreeVariations", "AssetBundle-NoTypeTree", "small.bundle");
        Directory.CreateDirectory(m_TestOutputFolder);
        Directory.SetCurrentDirectory(m_TestOutputFolder);
    }

    [TearDown]
    public void Teardown()
    {
        SqliteConnection.ClearAllPools();
        var testDir = new DirectoryInfo(m_TestOutputFolder);
        testDir.EnumerateFiles().ToList().ForEach(f => f.Delete());
        testDir.EnumerateDirectories().ToList().ForEach(d => d.Delete(true));
    }

    private static async Task<(int exitCode, string output)> RunAnalyze(params string[] args)
    {
        var commandArgs = new[] { "analyze" }.Concat(args).ToArray();
        var (exitCode, stdout, stderr) = await ConsoleTestHelper.RunCapturingOutput(commandArgs);
        return (exitCode, stdout + stderr);
    }

    [Test]
    public async Task Analyze_NothingAnalyzed_RemovesDatabaseOfPreviousRun()
    {
        var databasePath = SQLTestHelper.GetDatabasePath(m_TestOutputFolder);

        var (firstExitCode, _) = await RunAnalyze(m_AssetBundlePath, "-o", databasePath);
        Assert.AreEqual(0, firstExitCode);
        Assert.That(File.Exists(databasePath), Is.True);

        var (exitCode, output) = await RunAnalyze(m_NoTypeTreeBundle, "-o", databasePath);

        Assert.AreEqual(1, exitCode);
        StringAssert.Contains(NothingAnalyzedMessage, output);
        StringAssert.DoesNotContain("Database:", output);
        Assert.That(File.Exists(databasePath), Is.False, "Expected the overwritten database to be removed, not left empty");
    }

    // An input that matches no files must not touch the database a previous run left at the
    // output path (issue #138).
    [Test]
    public async Task Analyze_NoInputFiles_KeepsDatabaseOfPreviousRun()
    {
        var databasePath = SQLTestHelper.GetDatabasePath(m_TestOutputFolder);

        var (firstExitCode, _) = await RunAnalyze(m_AssetBundlePath, "-o", databasePath);
        Assert.AreEqual(0, firstExitCode);
        var previousContents = File.ReadAllBytes(databasePath);

        var emptyFolder = Path.Combine(m_TestOutputFolder, "empty_input");
        Directory.CreateDirectory(emptyFolder);
        var (exitCode, output) = await RunAnalyze(emptyFolder, "-o", databasePath);

        Assert.AreEqual(1, exitCode);
        StringAssert.Contains("the input paths matched no files to analyze", output);
        StringAssert.DoesNotContain("Overwriting existing database", output);
        Assert.That(File.Exists(databasePath), Is.True);
        CollectionAssert.AreEqual(previousContents, File.ReadAllBytes(databasePath));
    }

    [Test]
    public async Task Analyze_SomeFilesFailed_SucceedsAndKeepsDatabase()
    {
        var inputFolder = Path.Combine(m_TestOutputFolder, "mixed_input");
        Directory.CreateDirectory(inputFolder);
        File.Copy(m_AssetBundlePath, Path.Combine(inputFolder, Path.GetFileName(m_AssetBundlePath)));
        File.Copy(m_NoTypeTreeBundle, Path.Combine(inputFolder, Path.GetFileName(m_NoTypeTreeBundle)));

        var databasePath = SQLTestHelper.GetDatabasePath(m_TestOutputFolder);

        var (exitCode, output) = await RunAnalyze(inputFolder, "-o", databasePath);

        Assert.AreEqual(0, exitCode);
        StringAssert.Contains("Successfully processed files: 1", output);
        StringAssert.Contains("Files without TypeTrees: 1", output);
        StringAssert.DoesNotContain(NothingAnalyzedMessage, output);
        Assert.That(File.Exists(databasePath), Is.True);
    }

    // Without -o the database goes to database.db in the current directory, so the full path is
    // printed to show where it went.
    [Test]
    public async Task Analyze_Succeeds_PrintsFullDatabasePath()
    {
        var (exitCode, output) = await RunAnalyze(m_AssetBundlePath);

        Assert.AreEqual(0, exitCode);
        StringAssert.Contains($"Database: {Path.GetFullPath("database.db")}", output);
        Assert.That(File.Exists(Path.Combine(m_TestOutputFolder, "database.db")), Is.True);
    }

    // A file from a newer Unity than this build understands used to surface as whatever went wrong
    // first, which sent the reader looking for a corrupt file. The version is known before the file
    // is opened, so it is reported (issue #130).
    [Test]
    public async Task Analyze_VersionNewerThanSupported_ReportsTheVersion()
    {
        var newerFile = Path.Combine(m_TestOutputFolder, "future.assets");
        var bytes = File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "Data", "PlayerWithTypeTreesV26", "sharedassets1.assets"));

        // Derived rather than hardcoded so this does not churn as Unity adds versions. It has to
        // stay inside the range the detector considers plausible for a SerializedFile header,
        // otherwise the file is not recognised as one at all and analyze ignores it instead.
        var unsupportedVersion = SerializedFileDetector.MaxMetadataParseVersion + 1;

        // The version is a big-endian uint32 at offset 8 of the header.
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), unsupportedVersion);
        File.WriteAllBytes(newerFile, bytes);

        var (exitCode, output) = await RunAnalyze(newerFile, "-o", SQLTestHelper.GetDatabasePath(m_TestOutputFolder));

        Assert.AreEqual(1, exitCode);
        StringAssert.Contains($"version {unsupportedVersion}", output);
        StringAssert.Contains($"supports up to version {SerializedFileDetector.MaxMetadataParseVersion}", output);
    }
}
