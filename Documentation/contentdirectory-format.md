# Content Directory Format

Content directories are a build pipeline introduced in Unity 6.6 for shipping a project's assets as
separate content builds that load alongside a Player build. They are designed as a newer alternative to
[AssetBundles](assetbundle-format.md), with automatic de-duplication of shared content and per-asset
dependency tracking. For the full picture — what
they are, how to build them, and the APIs for loading content — see Unity's Manual topic
[Use content directories to load assets at runtime](https://docs.unity3d.com/6000.6/Documentation/Manual/content-directories.html).

This page focuses on the parts that matter when inspecting a content directory build with
UnityDataTool. It complements the higher-level [Overview of Unity Content](unity-content-format.md),
which introduces SerializedFiles and Unity Archives.

## What a content directory build produces

A content directory build produces the same kinds of data as any other Unity build — SerializedFiles
holding the serialized objects, plus companion `.resS` (texture/mesh) and `.resource` (audio/video)
files — together with a build manifest that records what is needed to load the content at runtime.

The output can be written as loose files or packed into a Unity Archive, so UnityDataTool opens it the
same way it opens Player and AssetBundle content.

An example build, used for testing, can be found in `TestCommon/Data/LeadingEdgeBuilds/ContentDirectory`.
The `ContentLayout.json` excerpts on this page come from its layout in
`TestCommon/Data/LeadingEdgeBuilds/BuildReport-ContentDirectory`, which uses the version 5 schema
written by Unity 7000.0. Unity 6.7 writes version 3, where stable ids are hashes, and Unity 6.6 writes
version 2, which names some fields differently — see
[Schema versioning](contentlayout.md#schema-versioning).

The files use technical, content-hash-based names, rather than the familiar `level0` / `sharedassets`
names of a Player build or the user-specified names of AssetBundles. You do not need to understand the
internal file layout for typical usage — defining what to build, running builds, and loading content
at runtime. This page goes into that detail to help interpret UnityDataTool output in the cases where a
closer look is useful.

> [!IMPORTANT]
> The details of what is *inside* a content directory are subject to change. The stable, supported
> surface is the build and load API and the observable loading behavior. The on-disk data
> representation described here continues to be optimized for size, performance, and incremental-build
> efficiency, so treat the specifics below as informational — do not build tooling that hard-codes
> them.

## Content Files

The SerializedFiles in a content directory are referred to as **Content Files**. They use the same
underlying SerializedFile format as Player builds and AssetBundles — UnityDataTool reads them the same
way — but follow different conventions for naming and for how references between files are recorded.
Content Files were introduced for building subscenes with the Entities package, and content
directories build on the same mechanism.

There is a low-level public API for Content Files
([`Unity.Loading.ContentFile`](https://docs.unity3d.com/ScriptReference/Unity.Loading.ContentFile.html)),
but the content directory loading API encapsulates it and is the recommended way to access content at
runtime.

## File naming

Every build artifact is named by the hash of its own content:

- **Content Files** use the `.cf` extension (for example `52974f2a9240c675dfcb9f6cf549e3ad.cf`).
- **`.resS`** files hold streamed texture and mesh data.
- **`.resource`** files hold audio and video data.

Because the name is a hash of the content, two artifacts with identical content collapse to the same
file — this is how the pipeline de-duplicates shared content automatically. The `.resS` and
`.resource` data files are granular in the same way as Content Files: a single texture, mesh, or audio
clip per file, each named by its content hash.

A Unity object references data inside a `.resS`/`.resource` file by a content-addressable path of the
form `cah:/<hash>`. This, and the way it differs from AssetBundle and Player builds, is covered in
[References to resource files](#references-to-resource-files) below.

The extensions are informational. The build manifest, content layout and loading system as a whole identifies content by its hash, not by file extension, and the extension is not required to resolve content. 

Currently extensions are present both for loose files and for entries packed inside an archive, but
it is best to avoid assumption that the extensions are always present.

### The build manifest

The build manifest is a JSON file, also named by its content hash (for example
`9925b5ee80c7a1d6e0b80d5ece1e8665.json`). It records everything needed to load the content: the list of
Content Files, their dependencies, and the loadable objects and scenes. Its schema is internal and may
change substantially, so this page does not document it. Instead, use
[`ContentLayout.json`](contentlayout.md), which presents the same information (plus source-asset
mapping) in a stable, tool-friendly form.

A small `BuildManifestHash.txt` file records the hash of the manifest, so a tool can find the current
manifest by reading that pointer. When the build is packed into an archive, `BuildManifestHash.txt`
sits outside the archive while the manifest itself is inside it.

### Archives

When the content is packed rather than written loose, `BuildPipeline.BuildContentDirectory()` puts it
all into a single Unity Archive named `content0.archive`. The Addressables package, however, supports
splitting the output into multiple archives (`content0.archive`, `content1.archive`, ...) based on a
maximum-size heuristic. Custom tooling could also perform a loose build and then package the content
into one or more archives as a post-processing "packaging" step, using
[`ContentBuildInterface.ArchiveAndCompress`](https://docs.unity3d.com/ScriptReference/Build.Content.ContentBuildInterface.ArchiveAndCompress.html).

From Unity 6.7 onward, when a content directory is registered the loader mounts every file in the folder
with the `.archive` extension (case-insensitive), whatever its name. Archives and loose files can be
mixed in the same folder. Subfolders are not searched.

In Unity 6.6 the loader only mounts archives with sequential names — `content0.archive`,
`content1.archive`, `content2.archive`, and so on — stopping at the first gap in the numbering.

Once all the archives are mounted, references between Content Files, and from Content Files to the
`.resS`/`.resource` data files, resolve through the `cah:/` scheme exactly as they do for loose files.
Archives serve two purposes: reducing the file-system overhead of many loose files in a folder, and
applying compression.

## Build layout granularity

The build layout is highly granular. Typically each source asset becomes its own Content File, and
many files contain just a single Unity object (a Material, Shader, Texture, AudioClip, and so on). A
few grouping rules shape the result:

- **Scenes and Prefabs** store their whole GameObject/Component hierarchy together in a single Content
  File, just as they are represented in the Editor (see [Scenes](#scenes) below).
- **Assets with sub-assets** are split across multiple Content Files. For example an FBX is separated
  so that the component hierarchy and the meshes land in different files.
- **Scripts**: a `MonoScript` records the class name, namespace and assembly of a MonoBehaviour or
  ScriptableObject. In Unity 6.6 and 6.7 all the `MonoScript` objects in the build share a single
  Content File. From Unity 7000.0 each Content File holds a copy of the `MonoScript` objects its own
  objects use. The objects are tiny, so repeating them costs little. A Content File per `MonoScript`
  would add a lot of overhead for very little data, and the single shared file was a dependency of
  almost everything that changed whenever any script changed.
- **Circular direct references are best avoided.** How a cycle shows up in the build output depends
  on the Unity version — see [Circular references](#circular-references) below.

Unity's two built-in resource files are handled in different ways:

- **`unity default resources`** is referenced but not included in the build, because those resources
  are always present in the Player that loads the content directory. The manifest carries an entry
  for it with no content hash (see [Stable ids](contentlayout.md#stable-ids) for how
  `ContentLayout.json` marks it); references to it resolve through the runtime's
  built-in resource mechanism and the `PersistentManager`, rather than through the
  `ContentLoadManager` that manages Content Files.
- **`Resources/unity_builtin_extra`** gets no such special treatment: any referenced objects from it
  (for example the default sprite material and its shader) are included directly in the content
  directory output, in a Content File named by its content hash just like any other file in the
  build. This is because the `unity_builtin_extra` file in a Player is generated per build and
  contains only the project's "Always Included Shaders" — copying the referenced objects into the
  content directory makes it independent of what a particular Player build happens to contain.

### Circular references

A circular reference is a loop of direct references between objects that the rules above would place
in different Content Files — for example two ScriptableObject assets that reference each other, or a
Prefab whose component references a ScriptableObject that references the Prefab back. Only direct
references count: a `Loadable` or `LoadableSceneId` reference does not create a dependency between
files, so converting one of the references in the loop into a `Loadable` breaks the cycle. Scenes
are never part of a cycle, because Unity does not support direct references to objects inside a
scene.

**Unity 6.6** merges each cycle at build time. All the objects that would have formed the loop are
written into a single Content File, so the dependencies between Content Files never contain a cycle.
In [`ContentLayout.json`](contentlayout.md) the merged file is one `SerializedFiles` entry whose
`SourceAssets` lists every asset in the loop. The build prints a warning that it detected circular
reference loops, and the Editor log lists the assets involved in each one. A long chain of references
can pull many assets into one unexpectedly large Content File, and loading any of them loads them all.

**Unity 6.7** keeps the normal granular layout. Each asset in the loop stays in its own Content File
and the files reference each other in a cycle, which is visible in `ContentLayout.json` as
`SerializedFileDependencies` that lead back to the starting file. At runtime the files in a cycle are
loaded together as a single unit: loading any one of them loads all of them, and this is more
resource-intensive than loading files individually. The build prints a warning when it finds a cycle,
and fails if the combined size of the Content Files in a single cycle exceeds a limit (currently
64 MB).

Unity 6.7 also writes a `circularrefs.json` file to the build's directory in the
[build history](#build-history), listing each cycle with its files. A common pattern is a Prefab
that references a definition asset which references the Prefab back:

```json
{
    "clusters": [
        {
            "fileCount": 2,
            "combinedSizeBytes": 22656,
            "files": [
                {
                    "fileId": "3c9e1f0a7b2d48e6a15f0c8d9e2b4a71",
                    "guid": "3c9e1f0a7b2d48e6a15f0c8d9e2b4a71",
                    "path": "Assets/Items/Crate.prefab"
                },
                {
                    "fileId": "8d4a62b0e9f1475c9b3e1a0f6c7d2e58",
                    "guid": "8d4a62b0e9f1475c9b3e1a0f6c7d2e58",
                    "path": "Assets/Items/Definitions/Crate.asset"
                }
            ]
        }
    ]
}
```

The file is written for every build, with an empty `clusters` array when there are no cycles. Each
`fileId` is the file's identity hash, and `path` is the source asset the Content File was built from.
In Unity 6.7 the `fileId` is also the file's `StableId` in `ContentLayout.json`. From Unity 7000.0 the
`StableId` is the source tuple instead (see [Stable ids](contentlayout.md#stable-ids)), so match the
files by `guid` or `path`. In a large project this file is worth checking: it can list hundreds of cycles,
and a single cycle can span hundreds of files.

## Scenes

Content directory builds can include Unity Scenes. The build parameters only accept ScriptableObject
assets as roots, so a scene enters the build by being referenced through a `LoadableSceneId` field (a
small serializable struct identifying the scene) on an asset reachable from the roots. Every scene
referenced this way is added to the output, along with the assets the scene itself references. At
runtime, such a scene is loaded with `SceneManager.LoadSceneAsync(LoadableSceneId)` once the content
directory is registered.

Each scene produces exactly one Content File, containing only the scene's own GameObject/Component
hierarchy and scene settings objects. The assets the scene references (textures, materials, and so
on) are not packed with it — they land in their own Content Files following the normal
[granularity rules](#build-layout-granularity), and the scene's file reaches them through the
manifest dependency list. This differs from Player builds, where each scene comes with companion
`sharedassets` files holding its assets. Scene Content Files also differ in their object IDs: the
scene's objects get small sequential IDs (1, 2, 3, ...), rather than keeping the local file ids of
their source objects like other Content Files do.

In `ContentLayout.json` (schema details on the [ContentLayout.json](contentlayout.md) page), the
top-level `LoadableSceneIds` array lists each scene with its source path and the Content File that
holds it. From the reference build in `TestCommon/Data/LeadingEdgeBuilds`, which includes two small
scenes:

```json
"LoadableSceneIds": [
  { "GUID": "590cfeb4e0ff90f4e92f9e1262bcfe6f", "Path": "Assets/Scenes/Scene2.unity", "SerializedFile": 6 },
  { "GUID": "162c015549f8733449ac70ae78ad3aa5", "Path": "Assets/Scenes/Scene1.unity", "SerializedFile": 8 }
]
```

The scene's own `SerializedFiles` entry names the scene as its single source asset, and its
`StableId` contains the scene's GUID:

```json
{
  "Index": 8,
  "StableId": "cfid-162c015549f8733449ac70ae78ad3aa5-0-1",
  "ArtifactIndex": 8,
  "SourceAssets": [ "Assets/Scenes/Scene1.unity" ],
  "SerializedFileDependencies": [ 0, 1, 3 ]
}
```

Its `ArtifactIndex` points at the `BinaryArtifacts` entry whose `ContentHash` is
`c2bfff756611bff9a25c2c04ee01df66`, so this scene lives in `c2bfff756611bff9a25c2c04ee01df66.cf`. It
depends on three other files: the built-in `unity default resources` entry, the Content File built
from `Resources/unity_builtin_extra` (the default sprite material), and the file holding the Sprite
it shows.

A `LoadableSceneId` reference is an on-demand reference, like a `Loadable`: loading the referencing
file does not load the scene. The file holding the reference records the scene by path in its
`LoadableSceneDependencies`, not in `SerializedFileDependencies`, and nothing appears in its
external-reference table — the serialized `LoadableSceneId` field itself only holds the scene's
GUID. The reference build's `SceneList` asset, a ScriptableObject with a dictionary of
`LoadableSceneId` values, shows this:

```json
{
  "Index": 7,
  "StableId": "cfid-70a210050f71a924aa83be7146547111-0-1",
  "ArtifactIndex": 7,
  "SourceAssets": [ "Assets/ScriptableObjects/SceneList.asset" ],
  "LoadableSceneDependencies": [ "Assets/Scenes/Scene2.unity", "Assets/Scenes/Scene1.unity" ]
}
```

## Build history

Every Player and content directory build in Unity 6.6 and later records a **build history** — a set
of files, in a per-build directory, that describe how the build ran and what it produced. By default
these live under `Library/BuildHistory`. The build history is separate from the shipped content and
is not distributed with your application. For the full picture, see the Manual topic
[Analyze builds](https://docs.unity3d.com/6000.6/Documentation/Manual/build-analyze-builds.html).

Most of the files in a build history directory (the Trace Event Profile, `BuildLog.jsonl`,
`ScriptsOnlyCache.yaml`, `ContentSizeSummary.txt`, and others) are outside
the scope of UnityDataTool and are documented in the Manual's
[Build history file reference](https://docs.unity3d.com/6000.6/Documentation/Manual/build-history-file-reference.html).
`BuildReportSummary.json` is not imported either, but UnityDataTool reads its build start time to
pick the most recent build when several build history folders match (and
[`UnityDataModels`](../UnityDataModels/BuildReportSummary.cs) provides a convenience type for
reading it in your own code). Two files in the build history are directly relevant here:

* **[`ContentLayout.json`](contentlayout.md)** — maps the built content back to the source assets in
  the project and describes the dependencies between the produced files. It is the key file for
  understanding a content directory build. [`analyze`](command-analyze.md) imports it into queryable
  database tables and uses it to resolve the references between Content Files (see
  [ContentLayout in the Analyze Database](contentlayout-database.md)).
* **The BuildReport file** — the build report for the build, in the same SerializedFile format that
  UnityDataTool reads for Player and AssetBundle builds. In the build history it is named after the
  build session GUID (rather than the fixed `LastBuild.buildreport` name), so reports from multiple
  builds can sit side by side and be analyzed together. See [BuildReport Support](buildreport.md).

## References between Content Files

References between Content Files work differently from AssetBundles or Player builds, so they are worth
a closer look. In a content directory the reference information is stored **externally to the Content
File**, in the manifest, rather than in the file's own external-reference table. The manifest data is
reproduced in [`ContentLayout.json`](contentlayout.md), which is what the examples below use.

Consider `ContentDirectoryRoot.asset`, which directly references several ScriptableObjects. Its entry
in `ContentLayout.json` names the source asset, the artifact holding the file's content, and —
crucially — an ordered list of the files it depends on:

```json
{
  "Index": 13,
  "StableId": "cfid-52b43dad178849b42ac753005736e7bb-0-1",
  "ArtifactIndex": 13,
  "SourceAssets": [ "Assets/ScriptableObjects/ContentDirectoryRoot.asset" ],
  "SerializedFileDependencies": [ 10, 11, 2, 7, 14 ]
}
```

`BinaryArtifacts` entry 13 has the content hash `52974f2a9240c675dfcb9f6cf549e3ad`, so this asset
lives in `52974f2a9240c675dfcb9f6cf549e3ad.cf`. Dumping that file shows the object's references and
the file's external-reference table:

```
UnityDataTool dump --stdout 52974f2a9240c675dfcb9f6cf549e3ad.cf
```
```
External References
path(1): "cfid-4038ff673d390134d924b57fcbed0432-0-1" GUID: 00000000000000000000000000000000 Type: 0
path(2): "cfid-21679be819d6e9146a63bb02a7e51f2f-0-1" GUID: 00000000000000000000000000000000 Type: 0
path(3): "cfid-78532141fd7679a458405eb16bdb75fd-0-1" GUID: 00000000000000000000000000000000 Type: 0
path(4): "cfid-70a210050f71a924aa83be7146547111-0-1" GUID: 00000000000000000000000000000000 Type: 0
path(5): "cfid-eca09d6e300b43447a9452b97499c8b5-0-1" GUID: 00000000000000000000000000000000 Type: 0

ID: 11400000 (ClassID: 114) MonoBehaviour
  ...
      data[1] (SerializedKeyValue`2)
        key (string) SingleAudioClipLoadableReference
        value (PPtr<$ScriptableObject>)
          m_FileID (int) 2
          m_PathID (SInt64) 11400000
```

The external table lists the target files' stable ids, **not** the content-hash filenames. From
Unity 7000.0 each entry is exactly the target's `StableId` in `ContentLayout.json`
(`cfid-<guid>-<lfid>-<sourceType>`, see [Stable ids](contentlayout.md#stable-ids)). Unity 6.6 and 6.7
write the identity hash with a `.cfid` extension instead (for example
`4038ff673d390134d924b57fcbed0432.cfid`). Either way these strings are placeholders and never exist
as files on disk. This is intentional: if the
referencing file embedded the target's content hash, then a single property change could cascade — the
change would alter the target's hash, which would alter every file that referenced it, and so on up
through the build. A key goal of the content directory design is to reduce the amount of content
"churn" when doing updates, so references between Content Files now use an extra level of abstraction.

Because of that, the content of the external table is effectively ignored by the loading system for
Content File references. What counts is the ordered dependency list in the manifest. The
`"SerializedFileDependencies": [10, 11, 2, 7, 14]` array corresponds, in exact size and order, to the
five entries of the external table. Since Unity 7000.0 the external table names the same files, so
the two can be cross-checked by string equality, but the loader still resolves by position.

So resolving the reference to `SingleAudioClipLoadableReference` above:

1. The `PPtr` has `m_FileID` 2. A non-zero `m_FileID` is a 1-based index into the external table (0
   would mean "this same file").
2. Index 2 maps to the 2nd entry of `SerializedFileDependencies`, which is `11`.
3. `ContentLayout.json` entry with `"Index": 11` is `SingleAudioClipLoadableReference.asset`, whose
   `ArtifactIndex` leads to the content hash `5d827638a4a818fea6b4f50513078a96`.
4. The referenced file is therefore `5d827638a4a818fea6b4f50513078a96.cf`.

A partial mapping for this file, showing how `m_FileID` values in the external table resolve through
the dependency list `[10, 11, 2, 7, 14]` to a content-hash filename:

```mermaid
flowchart TD
    Root["<b>ContentDirectoryRoot</b><br/>cfid-52b43dad…-0-1<br/>file 52974f2a….cf<br/>deps [10, 11, 2, 7, 14]"]
    Loadable["<b>LoadableAudioClipReference</b><br/>Index 10 · cfid-4038ff67…-0-1<br/>file 59b4db61….cf"]
    Single["<b>SingleAudioClipLoadableReference</b><br/>Index 11 · cfid-21679be8…-0-1<br/>file 5d827638….cf"]

    Root -->|"m_FileID 1 → dep 10 → Index 10"| Loadable
    Root -->|"m_FileID 2 → dep 11 → Index 11"| Single
```

> [!NOTE]
> The external table's GUID column is all zeros for Content File references (as above). It is used only
> for built-in resource references, which resolve through the runtime's built-in resource mechanism
> instead of the manifest dependency list. The GUIDs in the external table are also used for binary
> SerializedFiles in the Editor (for example in AssetDatabase artifacts).

## References to resource files

The bulk of a texture, mesh, audio clip, or video clip is not stored in the Content File itself but in a
companion data file: a `.resS` file for texture and mesh data, a `.resource` file for audio and video.
A Unity object points at its data with a content-addressable path of the form `cah:/<hash>` (a single
slash; `cah` stands for "content-addressable hash"). Unlike the stable id placeholders used for
[references between Content Files](#references-between-content-files), the `<hash>` here is the real
content hash of the data file, so it resolves directly to `<hash>.resS` or `<hash>.resource` with no
manifest lookup.

The reference build in `TestCommon/Data/LeadingEdgeBuilds/ContentDirectory` deliberately includes
audio clips, a video clip and a texture, so it exercises both kinds of data file. Dumping the Content File built from
`Assets/Audio/a.mp3` shows the AudioClip pointing at its `.resource` file, and dumping the one holding
`Assets/Textures/GreenStatic.png`'s texture data shows the Texture2D pointing at its `.resS` file:

```
ID: 8300000 (ClassID: 83) AudioClip
  m_Name (string) a
  ...
  m_Resource (StreamedResource)
    m_Source (string) cah:/4226b5c16a50dab6eff0f08dd1253d4b
    m_Offset (FileSize) 0
    m_Size (UInt64) 47424
```
```
ID: 2800000 (ClassID: 28) Texture2D
  m_Name (string) GreenStatic
  m_StreamData (StreamingInfo)
    offset (UInt64) 0
    path (string) cah:/f0a44ad4a4babd121543fd44032928e7
```

So the AudioClip's data lives in `4226b5c16a50dab6eff0f08dd1253d4b.resource` and the texture's in
`f0a44ad4a4babd121543fd44032928e7.resS`.

### One resource per file, deduplicated across the build

Each `.resS` and `.resource` file holds a **single** distinct texture, mesh, audio clip, or video clip.
Because the file is named by its content hash, if several objects reference identical binary data — even
across separate source assets — they all point at the same `cah:/<hash>`, and the build stores that data
only once. Deduplication of shared resource data is therefore automatic, the same way it is for Content
Files.

This is the opposite of how AssetBundle and Player builds lay out resource data. There, all the `.resS`
data needed by a given SerializedFile is concatenated into one companion file belonging to that
SerializedFile (likewise for `.resource`), an object points into it by byte offset and size, and there is
no sharing between SerializedFiles — the same texture used by two bundles is written into each. Content
directories flip this to fine-grained, content-addressed, per-resource files that are shared across the
whole build.

### How the relationship is recorded

The relationship is recorded in two places, and [`analyze`](command-analyze.md) captures both:

* **In each object**, in the `StreamingInfo` / `StreamedResource` field shown above. This is the
  object-level link, and it is the only one available when you analyze the build output without its
  `ContentLayout.json`.
* **In `ContentLayout.json`**, as a file-level link from each Content File to the resource files it
  uses. This also gives the size of each resource file.

#### From the objects

Analyze records every such field in the `stream_data` table, whatever else was imported. See
[Stream data tables and views](analyzer-schema.md#stream-data-tables-and-views). `stream_data_view`
lists each object with its data file:

```sql
SELECT type, name, property_path, path, offset, size FROM stream_data_view ORDER BY type, name;
```
```
type       name                                                   property_path        path                                   offset  size
---------  -----------------------------------------------------  -------------------  -------------------------------------  ------  ------
AudioClip  6                                                      m_Resource           cah:/68c9d0b12420e1951eec7790bd0754fe  0       30688
AudioClip  a                                                      m_Resource           cah:/4226b5c16a50dab6eff0f08dd1253d4b  0       47424
Cubemap    Default-Skybox-Cubemap                                 m_StreamData         cah:/ea7c9fa2d58ef71544726747da8ade6d  0       524280
Texture2D  GreenStatic                                            m_StreamData         cah:/f0a44ad4a4babd121543fd44032928e7  0       215970
VideoClip  basic_clip_no_audio_160_100_1_1_50_100_H264            m_ExternalResources  cah:/8375d07750c65b463618348ca4bc470a  0       26720
VideoClip  clip_audio_eng_stereo_fra_mono_160_100_1_1_25_50_H264  m_ExternalResources  cah:/e3f2a9d0296a3f74d23f9f99be455927  0       34844
```

The offset is always 0 here, because each object's data is a whole file. When objects in different
Content Files have identical data they share one file, so several rows can have the same `path`, and
each of those objects includes the whole file in its `objects.size`. `stream_data_files_view` counts
each file once.

#### From ContentLayout.json

The file-level link is recorded in the `BinaryArtifacts` section
of [`ContentLayout.json`](contentlayout.md), not inside the Content File. Every artifact — each Content
File, each resource file, and the manifest — is an entry with a `Category` and a `Size`, and a Content
File's `ArtifactReferences` point at the resource artifacts it needs. Continuing the `a.mp3` example, its
`contentfile` artifact references the `audio` artifact whose content hash is the `cah:/` target seen
above:

```json
{ "Index": 9, "ContentHash": "b3ba255871c9b76532f851287302e7bf", "Category": "contentfile", "Size": 1416, "ArtifactReferences": [19] },
{ "Index": 19, "ContentHash": "4226b5c16a50dab6eff0f08dd1253d4b", "Category": "audio", "Size": 47424, "StoreUncompressed": true }
```

`StoreUncompressed` (from Unity 7000.0) marks data that is never compressed, even inside an archive, so
it stays readable in place. The build sets it for audio and video data.

When [`analyze`](command-analyze.md) imports the layout it preserves this: the artifacts land in
`content_layout_binary_artifacts` (keyed by `artifact_index`, with `category`, `size` and
`store_uncompressed`) and the
content-file → resource-file edges in `content_layout_artifact_references`. Resource files are not SerializedFiles, so they never appear
in the core `objects`/`serialized_files` tables, and `content_layout_binary_artifacts` is where their
file sizes are recorded. The `content_layout_resource_files_view` walks that edge for you; joined with the
source-asset table it shows which resource file each asset was built into:

```sql
SELECT sa.asset_path, rfv.data_filename, rfv.category, rfv.size
FROM content_layout_resource_files_view rfv
JOIN content_layout_source_assets sa ON sa.serialized_file_index = rfv.file_index
ORDER BY rfv.category, rfv.size;
```
```
asset_path                                                              data_filename                              category  size
----------------------------------------------------------------------  -----------------------------------------  --------  ------
Assets/Audio/6.mp3                                                      68c9d0b12420e1951eec7790bd0754fe.resource  audio     30688
Assets/Audio/a.mp3                                                      4226b5c16a50dab6eff0f08dd1253d4b.resource  audio     47424
Assets/Textures/GreenStatic.png                                         f0a44ad4a4babd121543fd44032928e7.resS      texture   215970
Resources/unity_builtin_extra                                           ea7c9fa2d58ef71544726747da8ade6d.resS      texture   524280
Assets/Video/basic_clip_no_audio_160_100_1_1_50_100_H264.mp4            8375d07750c65b463618348ca4bc470a.resource  video     26720
Assets/Video/clip_audio_eng_stereo_fra_mono_160_100_1_1_25_50_H264.mp4  e3f2a9d0296a3f74d23f9f99be455927.resource  video     34844
```

The fourth row is the default skybox Cubemap pulled in from `Resources/unity_builtin_extra` (see the
[granularity rules](#build-layout-granularity)). See [ContentLayout in the Analyze
Database](contentlayout-database.md) for the full set of `content_layout` tables and views.

## Inspecting content directory output with UnityDataTool

The `dump` and `serialized-file` commands can be used to inspect serialized files in a content directory.
If the content is distributed inside archive files (e.g. `content0.archive`) then the `archive` command
can be used to view or extract the content.

When you run [`analyze`](command-analyze.md) on a content directory build, analyze the **build
output together with its build history** by passing the build history folder with `--build-history`:

```bash
UnityDataTool analyze /path/to/ContentDirectory --build-history /path/to/Library/BuildHistory
```

Analyze locates the analyzed build's own directory inside the build history — by matching the
`BuildManifestHash` of each `ContentLayout.json` against the build's `BuildManifestHash.txt` — and
includes that directory's `ContentLayout.json` and `.buildreport` in the analysis. A stale layout
from a different build can never be picked up, and there is no need to identify the correct
build directory by hand.

Analyzing the build output alone records the objects, but not where they came from — and because the
references between Content Files live in the manifest rather than in the files themselves (see
[References between Content Files](#references-between-content-files) above), those references end up
in the `dangling_refs` table and analyze prints a warning. Including the build history fixes
both: the `ContentLayout.json` provides the source-asset mapping (imported as the
`content_layout` tables, see [ContentLayout in the Analyze Database](contentlayout-database.md)) and
the dependency information that analyze uses to resolve the references between Content Files.

The `.buildreport` brings in statistics about the build (how long it took etc). For content
directory builds there is no PackedAssets data, but other build_report_* tables will be populated.
If you do not need this extra data, pass the path of the correct `ContentLayout.json` file as a
regular input instead of using `--build-history`; the same `BuildManifestHash.txt` verification
applies, so a layout that does not match the build is rejected rather than producing misleading
results. See the [`analyze` command](command-analyze.md#contentdirectory-builds) page for the exact
input combinations.

## Related documentation

| Topic | Description |
|-------|-------------|
| [Use content directories to load assets at runtime](https://docs.unity3d.com/6000.6/Documentation/Manual/content-directories.html) | Unity Manual: what content directories are, and the APIs to build and load them. |
| [Analyze builds](https://docs.unity3d.com/6000.6/Documentation/Manual/build-analyze-builds.html) | Unity Manual: the build history and the build report. |
| [ContentLayout.json](contentlayout.md) | The build layout file that maps content directory output back to source assets. |
| [ContentLayout in the Analyze Database](contentlayout-database.md) | How `analyze` imports `ContentLayout.json` into queryable database tables. |
| [BuildReport Support](buildreport.md) | Analyzing Unity build report files with UnityDataTool. |
| [Overview of Unity Content](unity-content-format.md) | SerializedFiles, Unity Archives, and TypeTrees. |
| [AssetBundle Format](assetbundle-format.md) | The earlier system that content directories are a newer alternative to. |
