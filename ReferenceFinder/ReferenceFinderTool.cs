using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using Microsoft.Data.Sqlite;

namespace UnityDataTools.ReferenceFinder;

class ReferenceTreeNode
{
    public ReferenceTreeNode(long id)
    {
        Id = id;
    }

    public readonly long Id;
    public Dictionary<(long id, string propertyPath), ReferenceTreeNode> Children = new Dictionary<(long, string), ReferenceTreeNode>();
}

public class ReferenceFinderTool
{
    // Minimum analyze database schema version find-refs can read. Version 2 renamed the
    // assets/asset_view tables this tool queries to assetbundle_assets/assetbundle_asset_view
    // (issue #82), so an older database (version 1 or the pre-versioning 0) cannot be read.
    const long RequiredSchemaVersion = 2;

    SqliteCommand m_GetRefsCommand;
    SqliteCommand m_GetObjectCommand;
    List<ReferenceTreeNode> m_Roots = new List<ReferenceTreeNode>();
    HashSet<(long, string)> m_ProcessedObjects = new HashSet<(long, string)>();
    HashSet<long> m_LoadableObjectIds = new HashSet<long>();

    TextWriter m_Writer;

    public int FindReferences(string objectName, string objectType, string databasePath, string outputFile, bool findAll, bool toStdout = false)
    {
        var objectIds = new List<long>();
        using var db = OpenDatabase(databasePath);
        if (db == null)
        {
            return 1;
        }

        var checkRefsTableCmd = db.CreateCommand();
        checkRefsTableCmd.CommandText = "SELECT EXISTS (SELECT 1 FROM refs)";
        var hasRefs = checkRefsTableCmd.ExecuteScalar();
        if ((long)hasRefs == 0)
        {
            Console.WriteLine("Database 'refs' table empty! Make sure to not use the --skip-references option when generating the database");
            return 1;
        }

        SqliteCommand getObjectIds;

        if (objectType != null && objectType != "")
        {
            getObjectIds = db.CreateCommand();
            getObjectIds.CommandText = "SELECT id FROM object_view WHERE name = @name AND type = @type";
            getObjectIds.Parameters.AddWithValue("@type", objectType);
        }
        else
        {
            getObjectIds = db.CreateCommand();
            getObjectIds.CommandText = "SELECT id FROM object_view WHERE name = @name";
        }

        getObjectIds.Parameters.AddWithValue("@name", objectName);

        using (var reader = getObjectIds.ExecuteReader())
        {
            while (reader.Read())
            {
                objectIds.Add(reader.GetInt64(0));
            }
        }

        if (objectIds.Count == 0)
        {
            Console.WriteLine("No object found!");
            return 1;
        }

        return FindReferences(db, outputFile, objectIds, findAll, toStdout);
    }

    public int FindReferences(long objectId, string databasePath, string outputFile, bool findAll, bool toStdout = false)
    {
        var objectIds = new List<long>();
        using var db = OpenDatabase(databasePath);
        if (db == null)
        {
            return 1;
        }

        // Checked before the output file is opened, so that a wrong id does not truncate existing results.
        using (var checkObjectCmd = db.CreateCommand())
        {
            checkObjectCmd.CommandText = "SELECT EXISTS (SELECT 1 FROM object_view WHERE id = @id)";
            checkObjectCmd.Parameters.AddWithValue("@id", objectId);
            if ((long)checkObjectCmd.ExecuteScalar() == 0)
            {
                Console.WriteLine($"No object found with id {objectId}!");
                return 1;
            }
        }

        objectIds.Add(objectId);

        return FindReferences(db, outputFile, objectIds, findAll, toStdout);
    }

    // Opens the analyze database for reading. Uses SqliteConnectionStringBuilder (matching SQLiteWriter) rather than a
    // hand-written connection string, which used a legacy System.Data.SQLite keyword that Microsoft.Data.Sqlite rejects.
    static SqliteConnection OpenDatabase(string databasePath)
    {
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                ForeignKeys = false,
            }.ConnectionString;
            var db = new SqliteConnection(connectionString);
            db.Open();

            using (var versionCmd = db.CreateCommand())
            {
                versionCmd.CommandText = "PRAGMA user_version";
                var version = (long)versionCmd.ExecuteScalar();
                if (version < RequiredSchemaVersion)
                {
                    Console.WriteLine("The provided database uses an unsupported schema version. Re-run 'analyze' on the Unity content to regenerate it.");
                    db.Dispose();
                    return null;
                }
            }

            return db;
        }
        catch (Exception e)
        {
            Console.WriteLine($"Error opening database: {e.Message}");
            return null;
        }
    }

    int FindReferences(SqliteConnection db, string outputFile, IList<long> objectIds, bool findAll, bool toStdout)
    {
        m_Writer = toStdout ? Console.Out : new StreamWriter(outputFile);

        m_GetRefsCommand = db.CreateCommand();
        m_GetRefsCommand.CommandText = @"SELECT object, property_path, EXISTS (SELECT * FROM assetbundle_assets a WHERE a.object = r.object) FROM refs_view r WHERE referenced_object = @id";
        m_GetRefsCommand.Parameters.Add("@id", SqliteType.Integer);

        ReadContentLayoutLoadableObjects(db);

        // Resolve the 'm_Script' property path to its id once so the per-object script lookup below
        // filters on the indexed integer column instead of scanning the property_names table.
        long scriptPathId = -1;
        using (var scriptPathCmd = db.CreateCommand())
        {
            scriptPathCmd.CommandText = "SELECT id FROM property_names WHERE name = 'm_Script'";
            var result = scriptPathCmd.ExecuteScalar();
            if (result != null)
                scriptPathId = (long)result;
        }

        m_GetObjectCommand = db.CreateCommand();
        m_GetObjectCommand.CommandText =
            @"SELECT o.type, IFNULL(o.name, '') name,
            IIF(o.game_object IS NOT NULL,
	            (SELECT go.name || ' (id=' || go.id || ')'
	            FROM objects go
	            WHERE go.id = o.game_object),
	            '') game_object,
            IIF (o.type = 'MonoBehaviour',
	            (SELECT s.name FROM objects s
	            LEFT JOIN refs r
	            ON r.referenced_object = s.id AND r.property_path = @scriptPathId
	            WHERE r.object = o.id),
	            '') script
            FROM object_view o
            WHERE o.id =  @id";
        m_GetObjectCommand.Parameters.Add("@id", SqliteType.Integer);
        m_GetObjectCommand.Parameters.AddWithValue("@scriptPathId", scriptPathId);

        for (int i = 0; i < objectIds.Count; ++i)
        {
            var command = db.CreateCommand();
            command.CommandText = "SELECT name, type, archive, serialized_file FROM object_view WHERE id = @id";
            command.Parameters.AddWithValue("@id", objectIds[i]);

            using (var reader = command.ExecuteReader())
            {
                reader.Read();

                m_Writer.WriteLine($"Reference chains to {(reader.IsDBNull(0) ? "" : reader.GetString(0))}");
                m_Writer.WriteLine($"  ID:             {objectIds[i]}");
                m_Writer.WriteLine($"  Type:           {reader.GetString(1)}");
                m_Writer.WriteLine($"  Archive:        {(reader.IsDBNull(2) ? "" : reader.GetString(2))}");
                m_Writer.WriteLine($"  SerializedFile: {reader.GetString(3)}");
                m_Writer.WriteLine();
            }

            // Each object gets its own report: chains and visited objects must not carry over from the previous one.
            m_Roots.Clear();
            m_ProcessedObjects.Clear();
            ProcessReferences(objectIds[i], findAll);

            command.CommandText = "SELECT asset_name, archive, serialized_file FROM assetbundle_asset_view WHERE id = @id";

            // Chain roots from a ContentDirectory build are loadable objects, described by the
            // imported ContentLayout rather than by an AssetBundle's asset table.
            using var loadableCommand = m_LoadableObjectIds.Count > 0 ? db.CreateCommand() : null;
            if (loadableCommand != null)
            {
                // The guid is the loadable's identity in every layout version (v3 layouts no
                // longer record the asset path).
                loadableCommand.CommandText = "SELECT guid, filename FROM content_layout_loadable_objects_view WHERE object = @id";
                loadableCommand.Parameters.Add("@id", SqliteType.Integer);
            }

            foreach (var root in m_Roots)
            {
                command.Parameters["@id"].Value = root.Id;

                using (var reader = command.ExecuteReader())
                {
                    if (reader.Read())
                    {
                        m_Writer.WriteLine("Found reference in:");
                        m_Writer.WriteLine(reader.GetString(0));
                        m_Writer.WriteLine($"(Archive = {reader.GetString(1)}; SerializedFile = {reader.GetString(2)})");
                    }
                    else if (loadableCommand != null)
                    {
                        loadableCommand.Parameters["@id"].Value = root.Id;
                        using var loadableReader = loadableCommand.ExecuteReader();
                        if (loadableReader.Read())
                        {
                            m_Writer.WriteLine("Found reference in loadable:");
                            m_Writer.WriteLine($"GUID {loadableReader.GetString(0)}");
                            m_Writer.WriteLine($"(SerializedFile = {loadableReader.GetString(1)})");
                        }
                    }
                }

                OutputReferenceNode(root, "", 1);
                m_Writer.WriteLine();
            }

            m_Writer.WriteLine($"Analyzed {m_ProcessedObjects.Count} object(s).");
            m_Writer.WriteLine($"Found {m_Roots.Count} reference chain(s).");

            if (i < objectIds.Count - 1)
            {
                m_Writer.WriteLine();
                m_Writer.WriteLine(new string('*', 80));
                m_Writer.WriteLine();
            }
        }

        // Don't close Console.Out when writing to stdout; just flush it.
        if (toStdout)
            m_Writer.Flush();
        else
            m_Writer.Close();

        return 0;
    }

    void OutputReferenceNode(ReferenceTreeNode node, string propertyPath, int indentation)
    {
        var indent = new string(' ', indentation * 2);

        m_GetObjectCommand.Parameters["@id"].Value = node.Id;

        using (var reader = m_GetObjectCommand.ExecuteReader())
        {
            reader.Read();

            // game_object and script come from correlated subqueries that yield NULL when there is no matching row
            // (e.g. a ScriptableObject is a MonoBehaviour whose m_GameObject PPtr is 0, or a MonoBehaviour with no
            // m_Script reference), so both must be null-checked.
            var objectType = reader.GetString(0);
            var objectName = reader.GetString(1);
            var gameObject = reader.IsDBNull(2) ? "" : reader.GetString(2);
            var script = reader.IsDBNull(3) ? "" : reader.GetString(3);

            if (propertyPath != "")
            {
                m_Writer.Write(indent);
                m_Writer.WriteLine($"↓ {propertyPath}");
            }
            m_Writer.Write(indent);
            m_Writer.Write($"{objectType} (id={node.Id})");
            if (objectName != "")
                m_Writer.Write($" {objectName}");
            if (script != "")
                m_Writer.Write($" [Script = {script}]");
            if (gameObject != "")
                m_Writer.Write($" [Component of {gameObject}]");
            m_Writer.WriteLine();
        }

        foreach (var child in node.Children)
        {
            OutputReferenceNode(child.Value, child.Key.propertyPath, indentation + 1);
        }
    }

    // Loads the analyzed object ids of the loadables described by an imported ContentLayout.
    // These are the addressable entry points of a ContentDirectory build, so like an
    // AssetBundle's assets they complete a reference chain. Empty when the database has no
    // content_layout tables (they are only created when a ContentLayout.json was analyzed).
    void ReadContentLayoutLoadableObjects(SqliteConnection db)
    {
        using var checkCmd = db.CreateCommand();
        checkCmd.CommandText = "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'view' AND name = 'content_layout_loadable_objects_view')";
        if ((long)checkCmd.ExecuteScalar() == 0)
        {
            return;
        }

        using var loadablesCmd = db.CreateCommand();
        loadablesCmd.CommandText = "SELECT object FROM content_layout_loadable_objects_view WHERE object IS NOT NULL";
        using var reader = loadablesCmd.ExecuteReader();
        while (reader.Read())
        {
            m_LoadableObjectIds.Add(reader.GetInt64(0));
        }
    }

    ReferenceTreeNode ProcessReferences(long id, bool findAll)
    {
        var references = new List<(long id, string propertyPath, bool isAsset)>();

        m_GetRefsCommand.Parameters["@id"].Value = id;

        using (var reader = m_GetRefsCommand.ExecuteReader())
        {
            while (reader.Read())
            {
                var referencingObject = reader.GetInt64(0);
                references.Add((referencingObject, reader.GetString(1),
                    reader.GetBoolean(2) || m_LoadableObjectIds.Contains(referencingObject)));
            }
        }

        ReferenceTreeNode node = new ReferenceTreeNode(id);
        var wasUsed = false;

        foreach (var reference in references)
        {
            if (!m_ProcessedObjects.Contains((reference.id, findAll ? reference.propertyPath : "")))
            {
                m_ProcessedObjects.Add((reference.id, findAll ? reference.propertyPath : ""));

                if (reference.isAsset)
                {
                    var assetNode = new ReferenceTreeNode(reference.id);
                    m_Roots.Add(assetNode);
                    assetNode.Children.Add((reference.id, reference.propertyPath), node);
                    wasUsed = true;
                }
                else
                {
                    var parentNode = ProcessReferences(reference.id, findAll);
                    if (parentNode != null)
                    {
                        parentNode.Children.Add((reference.id, reference.propertyPath), node);
                        wasUsed = true;
                    }
                }
            }
        }

        return wasUsed ? node : null;
    }
}
