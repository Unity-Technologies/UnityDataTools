// This file defines the structure of the ContentLayout.json file produced by BuildPipeline.BuildContentDirectory
// (available starting in Unity 6.6).
//
// See Documentation/contentlayout.md for further details.
//
// ContentLayout always represents the latest schema version (currently 5, written by Unity 7000.0).
// It also reads versions 3 (Unity 6.7) and 4, which share its JSON shape. The version 2 schema
// (Unity 6.6) is defined in ContentLayoutV2.cs as UnityDataTools.Models.V2.ContentLayout.
using System;

namespace UnityDataTools.Models
{
    /// <summary>
    /// Category strings used by <see cref="BinaryArtifact.Category"/>.
    /// </summary>
    public static class BuildArtifactCategory
    {
        /// <summary>Texture data, written to a streaming resource (.resS) file.</summary>
        public const string Texture = "texture";

        /// <summary>Mesh data, written to a streaming resource (.resS) file.</summary>
        public const string Mesh = "mesh";

        /// <summary>Audio data, written to a resource (.resource) file.</summary>
        public const string Audio = "audio";

        /// <summary>Video data, written to a resource (.resource) file.</summary>
        public const string Video = "video";

        /// <summary>A SerializedFile / Content File (.cf).</summary>
        public const string ContentFile = "contentfile";

        /// <summary>A manifest file (.json).</summary>
        public const string Manifest = "manifest";
    }

    /// <summary>
    /// Reads the "cfid-&lt;guid&gt;-&lt;lfid&gt;-&lt;sourceType&gt;" form of <see cref="SerializedFileLayout.StableId"/>
    /// written from layout version 4. See Documentation/contentlayout.md#stable-ids.
    /// </summary>
    public static class ContentFileStableId
    {
        public const string Prefix = "cfid-";

        /// <summary>Source type of the built-in "unity default resources" entry.</summary>
        public const int DefaultResourcesSourceType = 5;

        // Also hard-coded in content_layout_serialized_files_view (ContentLayoutViews.sql).
        public const string DefaultResourcesPath = "Library/unity default resources";

        /// <summary>The source type at the end of the tuple, or -1 if the id is not in tuple form.</summary>
        public static int GetSourceType(string stableId)
        {
            // The lfid can be negative, so the source type follows the last '-'.
            if (stableId == null || !stableId.StartsWith(Prefix, StringComparison.Ordinal))
                return -1;

            var separator = stableId.LastIndexOf('-');
            return int.TryParse(stableId.AsSpan(separator + 1), out var sourceType) ? sourceType : -1;
        }

        /// <summary>The resource path of a built-in entry. Version 3 already uses the path as the stable id.</summary>
        public static string GetBuiltInPath(string stableId)
        {
            return stableId.StartsWith(Prefix, StringComparison.Ordinal) ? DefaultResourcesPath : stableId;
        }
    }

    /// <summary>
    /// Describes a SerializedFile in the build output.
    /// </summary>
    public struct SerializedFileLayout
    {
        /// <summary>Index of this entry inside <see cref="ContentLayout.SerializedFiles"/>.</summary>
        public int Index;

        /// <summary>Identity of this SerializedFile, used to reference it from other SerializedFiles in a
        /// way that doesn't break when the content changes: the source tuple
        /// "cfid-&lt;guid&gt;-&lt;lfid&gt;-&lt;sourceType&gt;" (see <see cref="ContentFileStableId"/>), identical to
        /// the external reference paths in the built files. Version 3 uses an identity hash, or the
        /// resource path for the built-in entry.</summary>
        public string StableId;

        /// <summary>True for synthetic entries representing built-in Unity resources that are not produced
        /// by the build (currently only "Library/unity default resources"); such entries resolve through
        /// the PersistentManager at runtime and have no artifact. Version 3 only: removed from the json in
        /// version 4, where the source type (DefaultResources) identifies the entry and the parser sets
        /// this field from it.</summary>
        public bool IsBuiltIn;

        /// <summary>The source assets included in this SerializedFile.</summary>
        public string[] SourceAssets;

        /// <summary>Indices into the containing <see cref="ContentLayout.SerializedFiles"/> array, identifying
        /// other SerializedFiles that need to be loaded prior to loading this SerializedFile.</summary>
        public int[] SerializedFileDependencies;

        /// <summary>Indices into <see cref="ContentLayout.LoadableObjectIds"/> for loadable objects
        /// referenced from this SerializedFile.</summary>
        public int[] LoadableDependencies;

        /// <summary>Scene paths for scenes referenced from this SerializedFile.</summary>
        public string[] LoadableSceneDependencies;

        /// <summary>Index into <see cref="ContentLayout.BinaryArtifacts"/> for the artifact holding this
        /// SerializedFile's content, or -1 for the built-in entry, which has no artifact.</summary>
        public int ArtifactIndex;
    }

    /// <summary>
    /// Records a loadable object in the build. Listed at the top level of the ContentLayout so that a
    /// loadable's identity is described independently of the SerializedFile that happens to contain it.
    /// Referenced by index from <see cref="SerializedFileLayout.LoadableDependencies"/> and
    /// <see cref="ContentLayout.RootAssets"/>.
    /// </summary>
    public class LoadableObjectIdLayout
    {
        /// <summary>AssetDatabase GUID of the source asset.</summary>
        public string GUID;

        /// <summary>Local file id of the object in the output SerializedFile when placed,
        /// otherwise the source local file id. Identical to the source id except for MonoScripts.</summary>
        public long LFID;

        /// <summary>Identifier type of the source object.</summary>
        public int IdentifierType;

        /// <summary>Index into <see cref="ContentLayout.SerializedFiles"/> for the file that contains this
        /// loadable, or -1 if it was dropped (e.g. server build shader references).</summary>
        public int SerializedFile = -1;
    }

    /// <summary>
    /// Records a scene exposed as loadable in the build, and the SerializedFile that contains it.
    /// </summary>
    public class LoadableSceneIdLayout
    {
        /// <summary>AssetDatabase GUID of the scene.</summary>
        public string GUID;

        /// <summary>Scene path.</summary>
        public string Path;

        /// <summary>Index into <see cref="ContentLayout.SerializedFiles"/>, or -1 if not mapped.</summary>
        public int SerializedFile = -1;
    }

    /// <summary>
    /// Describes a binary artifact produced by the build (SerializedFile, streaming resource, manifest, etc.).
    /// </summary>
    public class BinaryArtifact
    {
        /// <summary>Index of this entry inside <see cref="ContentLayout.BinaryArtifacts"/>.</summary>
        public int Index;

        /// <summary>Content addressable hash. For ContentFile artifacts, the matching
        /// <see cref="SerializedFileLayout"/> references this entry via
        /// <see cref="SerializedFileLayout.ArtifactIndex"/>.</summary>
        public string ContentHash;

        /// <summary>One of the strings in <see cref="BuildArtifactCategory"/>.</summary>
        public string Category;

        /// <summary>Size in bytes.</summary>
        public ulong Size;

        /// <summary>True when the artifact must be stored uncompressed, also inside an archive or pack file,
        /// so its bytes stay readable in place (e.g. audio and video data). Written from version 5, and
        /// only when true.</summary>
        public bool StoreUncompressed;

        /// <summary>Indices into <see cref="ContentLayout.BinaryArtifacts"/> identifying additional artifacts
        /// referenced from this one (e.g. mesh, audio).
        /// Note: this does not track references to other ContentFiles — those are recorded in
        /// <see cref="SerializedFileLayout.SerializedFileDependencies"/>.</summary>
        public int[] ArtifactReferences;

        /// <summary>The on-disk file extension for this artifact, derived from <see cref="Category"/>.
        /// For unrecognized categories, returns the category name.</summary>
        public string FileExtension
        {
            get
            {
                switch (Category)
                {
                    case BuildArtifactCategory.Texture:
                    case BuildArtifactCategory.Mesh:
                        return ".resS";
                    case BuildArtifactCategory.Audio:
                    case BuildArtifactCategory.Video:
                        return ".resource";
                    case BuildArtifactCategory.ContentFile:
                        return ".cf";
                    case BuildArtifactCategory.Manifest:
                        return ".json";
                    default:
                        return string.IsNullOrEmpty(Category) ? "" : "." + Category;
                }
            }
        }
    }

    /// <summary>
    /// In-memory representation of the ContentLayout.json file written by the build.
    ///
    /// The Layout is a companion to the BuildManifest, recording additional details about the build
    /// (including source assets and information about which source object each loadable refers to).
    /// It is not shipped with the build; it exists for tools and tests that analyze build output.
    /// The schema is subject to change and there is currently no backward compatibility.
    /// </summary>
    public class ContentLayout
    {
        /// <summary>The schema version this type represents.</summary>
        // v1 -> v2: added OutputLFID to LoadableObjectIds entries.
        // v2 -> v3: ObjectIdHash deleted. LoadableObjectIds entries trimmed to {GUID, LFID,
        //           IdentifierType, SerializedFile}; LoadableDependencies and RootAssets became
        //           indices into LoadableObjectIds. SerializedFiles entries carry StableId
        //           (the identity hash, no extension) instead of ID, and ArtifactIndex (index
        //           into BinaryArtifacts) instead of ContentHash.
        // v3 -> v4: StableId changed from the identity hash to the source tuple string
        //           "cfid-<guid>-<lfid>-<sourceType>". IsBuiltIn removed: the built-in entry is a
        //           tuple of source type DefaultResources.
        // v4 -> v5: BinaryArtifacts entries carry StoreUncompressed, written only when true.
        public const int CurrentVersion = 5;

        /// <summary>Schema version of the ContentLayout.json file.</summary>
        public int Version;

        /// <summary>Hash of the BuildManifest this layout corresponds to.</summary>
        public string BuildManifestHash;

        /// <summary>The SerializedFiles in the build output.</summary>
        public SerializedFileLayout[] SerializedFiles;

        /// <summary>Indices into <see cref="LoadableObjectIds"/> of the root assets, in root input order.</summary>
        public int[] RootAssets;

        /// <summary>Loadable objects in the build.</summary>
        public LoadableObjectIdLayout[] LoadableObjectIds;

        /// <summary>Loadable scenes in the build.</summary>
        public LoadableSceneIdLayout[] LoadableSceneIds;

        /// <summary>Binary artifacts produced by the build.</summary>
        public BinaryArtifact[] BinaryArtifacts;
    }
}
