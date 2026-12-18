# WinHFS+ Lab 0.13 preview • Writable image workspace

## Try it in Explorer

1. Extract the complete package into a writable local folder. Keep the two lab images next to WinHFSPlus-Lab.exe. WinFsp 2.1 or later in the 2.x series is required for mounts.
2. Double-click **WinHFSPlus-Lab.exe** without administrator rights. It opens workspace.img read-only and creates a new 4 MiB Session-*.img beside the program. The console reports the file and drive letter. Each launch uses a new copy. No Mac drive is needed.
3. In Explorer, open the assigned drive. Try a small text file under Documents. Create folders, copy or move files, rename folders with contents, and delete test files and empty folders. Editors that need extended attributes or special Windows metadata may fail. Do not rely on Recycle Bin recovery.
4. Close windows using that drive. Press Enter in the console to unmount. The session copy persists. If an operation fails or the app is interrupted, discard that copy and start from the original.

Use only disposable test data. These are synthetic fixtures for WinHFS+, not complete macOS filesystems. Do not attach them using other disk tools or restore a modified image onto a real drive. The normal manager, CLI, automatic mounts and physical disk reader remain read-only.

## Resume or edit without Explorer

From PowerShell in the extracted directory, the following commands show a full session and a sequence of offline edits. All output names must be new. Use a free drive letter. To continue from an earlier session, substitute its filename for workspace.img and choose a new output name.

    .\WinHFSPlus-Lab.exe workspace workspace.img session.img M:

After unmounting, list or extract from a copy using the normal read-only CLI. The offline example starts a separate series of copies and needs no drive letter.

    .\WinHFSPlus-CLI.exe list session.img
    .\WinHFSPlus-Lab.exe edit workspace.img a.img mkdir '\Drafts'
    .\WinHFSPlus-Lab.exe edit a.img b.img create '\Drafts\Example.txt'
    .\WinHFSPlus-Lab.exe edit b.img c.img resize '\Drafts\Example.txt' 8192
    .\WinHFSPlus-Lab.exe edit c.img d.img rename '\Drafts\Example.txt' '\Drafts\Notes.txt'
    .\WinHFSPlus-Lab.exe edit d.img e.img move '\Drafts\Notes.txt' '\Documents\Notes.txt'
    .\WinHFSPlus-Lab.exe edit e.img f.img delete '\Drafts'
    .\WinHFSPlus-CLI.exe list f.img

Use full volume-relative paths for both names. Sizes are bytes. Growing a file exposes zeros, shrinking releases whole blocks and clears the truncated tail. Move and rename preserve the catalog ID. Delete requires an empty directory. The offline commands refuse replacement. A Windows rename can replace a regular file when the caller explicitly requests it.

## Metadata operations

See [Mac metadata](../Mac-metadata.md) for the read-only commands. To test changes on a separate disposable clone, use PowerShell in the package folder.

    [IO.File]::WriteAllBytes("$PWD\label.bin", [Text.Encoding]::UTF8.GetBytes('new label'))
    .\WinHFSPlus-Lab.exe setattr metadata.img changed.img '\Documents\Welcome.txt' org.winhfsplus.label label.bin
    .\WinHFSPlus-CLI.exe metadata changed.img '\Documents\Welcome.txt'
    .\WinHFSPlus-Lab.exe rmattr changed.img cleaned.img '\Documents\Welcome.txt' org.winhfsplus.label

Use com.apple.ResourceFork for a resource fork or com.apple.FinderInfo for a 32-byte FinderInfo value. The input file limit is 16 MiB. Attribute edits require available space in the existing attributes B-tree. Inline and fork-backed values can be replaced, deleted, moved with the catalog entry and independently read back. Reserved security and compression keys are restricted. Metadata edits use the explicit commands, not Windows stream writes. Replacing a file with a different file also replaces its metadata.

## Workspace limits and tests

* workspace.img is a synthetic 4 MiB volume with roughly 2.76 MiB available. The workspace engine supports a strict subset of raw journaled HFS+ v4 images with 4096-byte allocation blocks, 4096-byte catalog nodes, 512-byte journal sectors, matching structural header fields and a single catalog node map. It requires a clean internal journal, an exact allocation accounting check and supported catalog flags and filenames. The 128 MiB volume limit is removed. A clone is still a full copy. Check available disk space first.
* Forks can extend past eight runs using the extents overflow tree. Large attributes use their own continuation records. The catalog tree is repacked inside a fixed preallocated fork, including key, thread, index, sibling, bitmap and valence updates. Catalog capacity or the size of one journal transaction can limit an operation before the disk fills. The catalog writer supports one header-node bitmap (up to 30,720 catalog nodes). Existing auxiliary trees must have compatible headers and enough space. The workspace uses printable ASCII and decomposable Latin names with combining marks. It does not implement full Apple Unicode collation, Mac ownership enforcement, hard links, extended Windows attributes or ACL changes.
* New blocks are initialized before publication. Changes to live data and metadata pass through the journal. WinFsp writes are divided into chunks of up to 256 KiB. File saves, recursive copies and multi-step Windows actions are not atomic as a whole. Pending journals are refused. No general recovery tool is included.
* Run .\WinHFSPlus-Lab.exe test for the in-memory tests. These cover allocation, fragmented extension, zeroing, deletion, replacement, subtree moves, name collisions, free-space rejection, catalog splitting and collapsing, and interrupted resizes. Live WinFsp checks used Windows file APIs on copies, including independent hash comparison after a 700,123-byte copy and unmount. A fresh macOS image passed the [round trip](https://github.com/miron-p/WinHFSPlus/actions/runs/50181680982). No physical writes have been attempted.

## Legacy fixed-length patch experiment

This is a development tool for disposable images. The example runs without administrator access. Use **lab.img** only for initial testing. It is a synthetic fixture with a fragmented 517-byte file and enough metadata to exercise WinHFS+. It is not a complete filesystem for macOS or Disk Management.

## Run the test in PowerShell

From the extracted directory containing WinHFSPlus-Lab.exe, run

    .\WinHFSPlus-Lab.exe test
    .\WinHFSPlus-Lab.exe patch lab.img changed.img '\Docs\Café.txt' 511 574F524C4421
    .\WinHFSPlus-CLI.exe extract changed.img '\Docs\Café.txt' result.bin
    [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes("$PWD\result.bin"),511,6)

Expect WORLD! in place of !hello. The patch crosses two noncontiguous extents. The program opens the source read-only and refuses existing output names. Each run needs a fresh output name and enough space for a full copy. Keep the original and discard any interrupted or failed output.

## Optional WinFsp test

Choose an unused letter. Keep this terminal open.

    .\WinHFSPlus-Lab.exe mount lab.img session.img '\Docs\Café.txt' M:

Explorer can browse the cloned volume. Normal editor saves often replace or truncate a file and will fail. To exercise a supported write, use a second PowerShell window after confirming WinHFS+ has mounted the sample at M:.

    $f = [IO.File]::Open('M:\Docs\Café.txt','Open','ReadWrite','ReadWrite')
    try {
        $f.Position = 511
        $f.Write([Text.Encoding]::ASCII.GetBytes('WORLD!'),0,6)
        $f.Flush($true)
    } finally { $f.Dispose() }

Close all handles, press Enter in the first terminal, then use the read-only CLI to extract from session.img. The copy contains the changes. The source stays unchanged.

## Fixed-length patch limits

* This fixed-length patch command is specific to the lab. The code accepts local .img files containing a raw HFS+ v4 volume at offset zero. It requires a clean internal journal, matching primary and alternate volume headers, a 512-byte journal sector and extents it can validate. Many real volumes will be rejected. Use trusted synthetic data only. Do not write a modified image back to a real disk.
* Each operation modifies bytes within one existing regular file, updates its content and attribute timestamps, and updates volume modification time and write count. The transaction must fit one block list and at most 64 KiB of input per callback. Windows may split or combine requests. There is no whole-application save guarantee.
* No file creation, deletion, rename, truncation, extension, allocation, overflow support, arbitrary journal recovery, physical writes or mixed-disk writes. The ordinary manager and CLI still refuse pending journals.
* The writer flushes the block list and payload, publishes the end cursor, validates the log against its intended sectors, applies and flushes those sectors, then advances the start cursor. It handles ring wrap and both byte orders. A failed commit stops further writes. The tests replay only an expected transaction with a known sector plan. They do not prove survival of torn journal headers, storage failures or actual power loss.
* The synthetic WinFsp test on Windows 11 verified that an overwrite persisted after unmount, the source hash stayed unchanged and Windows rejected creation and growth. There has been no independent macOS mount, fsck_hfs validation, hardware power-loss test or physical HFS+ write test.

Format references include [Apple TN1150](https://developer.apple.com/library/archive/technotes/tn/tn1150.html), Apple's [journal structures](https://github.com/apple-oss-distributions/hfs/blob/main/core/hfs_journal.h) and [journal implementation](https://github.com/apple-oss-distributions/hfs/blob/main/core/hfs_journal.c).

WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos, https://github.com/winfsp/winfsp
