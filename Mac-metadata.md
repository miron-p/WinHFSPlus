# WinHFS+ 0.13 preview • Mac metadata and large volumes

## Archival copy

In **Copy / scan**, choose **Archival copy**. Start in an empty location on a separate disk. Keep the whole job private. Mac attributes can contain sensitive data. This format is for preservation. Copying Data alone back to a Mac will not restore metadata. Keep your original drive.

- Data and LongNames contain the expanded file contents. A SHA-256 digest in manifest.jsonl covers the logical bytes.
- Metadata contains one UTF-8 JSON record per archived file or folder. Its filename uses the eight-digit hexadecimal catalog ID followed by .json. The manifest's metadata field is the SHA-256 of that record. IDs are local to the source volume.
- Each record stores the original catalog component, parent ID, output path, timestamps as unsigned seconds since 1904 UTC (zero means unknown), owner and group IDs, BSD flags, mode, special field, compression code and link identity. Windows does not enforce the saved Mac permissions. Target filesystems may round dates.
- The streams array maps exact attribute names to numbered binary files alongside the JSON record. Each entry contains length and SHA-256. These files include available FinderInfo, Finder comments, tags, resource forks and other extended attributes. Binary values are preserved verbatim. Archive names never come from attribute keys.
- Decompressed files may have both a raw compression attribute and compressed resource backing. Do not apply those directly to an expanded file. For unsupported compression the app attempts to retain available raw metadata with a null output and reports the item as unsupported. This does not recover its logical contents.
- File hard links have distinct catalog IDs but share contentId and linkReference. The private inode directory stays hidden. Directory links and symlinks are excluded. This is not a Time Machine restore utility.
- Resume compares completed metadata files with source bytes. Interrupted metadata streams restart individually. The latest Resume-* folder contains the updated manifest and issues. Check it even when the file itself is readable.

The compression implementation follows the [decmpfs layouts](https://docs.rs/atlas-hfsplus/latest/atlas_hfsplus/compression/index.html) and [LZVN instruction format](https://github.com/lzfse/lzfse/blob/master/src/lzvn_decode_base.c). File links follow [Apple TN1150](https://developer.apple.com/library/archive/technotes/tn/tn1150.html).

## What the drive shows

The read-only WinFsp adapter exposes the main file and compatible Mac names as named streams. On Windows, open a normal PowerShell terminal in the package directory and mount the included synthetic demo with a free letter.

    .\WinHFSPlus-CLI.exe mount metadata.img M:

Use another terminal to list the streams.

    Get-Item -LiteralPath 'M:\Documents\Welcome.txt' -Stream *

The demo has a 25-byte data fork, a 10,240-byte binary test resource fork, 32 FinderInfo bytes and a 23-byte custom label. The resource bytes are test content, not a parsed classic Mac resource map. Press Enter in the mounting terminal to unmount.

Streams whose names contain forbidden Windows characters or collide under case folding are omitted from the Windows stream list. Use the exact Mac name with the image commands. The label com.apple.FinderInfo denotes the raw 32 catalog bytes, including any filesystem-specific fields. Attribute values, including binary property lists and access control data, are bytes. WinHFS+ does not run code or apply permissions from these records.

## Moving a file to exFAT

Use an uncompressed raw image and new output names. For a partitioned image, append the partition start offset in decimal bytes as the last argument to metadata, getattr or mac-copy. These image commands do not accept a mounted drive letter in place of the image.

    .\WinHFSPlus-CLI.exe metadata metadata.img '\Documents\Welcome.txt'
    .\WinHFSPlus-CLI.exe getattr metadata.img '\Documents\Welcome.txt' org.winhfsplus.label label.bin
    .\WinHFSPlus-CLI.exe mac-copy metadata.img '\Documents\Welcome.txt' Welcome.txt

The data file contains only the data fork. If metadata exists, an AppleDouble v2 ._ companion carries FinderInfo, attributes and the resource fork. Keep the two files together. For ordinary Explorer drag-and-drop, a destination unable to store named streams can discard them. There is no automatic conversion to AppleDouble during drag-and-drop.

The export rejects existing output names, unsupported streams, names above 127 UTF-8 bytes, an attribute section above 16 MiB or output beyond its 32-bit AppleDouble layout. A failed transfer can leave partial outputs. No restoration of POSIX ownership, dates, ACL semantics or complete directory trees is claimed. Check files on a Mac before relying on them.

## Test evidence

* The large-volume test uses a memory-backed sparse stream with a 12 TiB logical size. It places data at block 0x90000000 with 4096-byte blocks, edits a file above the 4 GiB offset, grows it and checks the allocation bitmap and data after reopening. It does not create a 12 TiB disk file. It is an addressing test, not a sustained throughput or million-file benchmark.
* Fragmentation tests force overflow records for both forks and continuation records for attributes. They check names, data, replacement, rename, release and space accounting. Live WinFsp tests compared both Windows streams with source bytes. A separate parser checked the exported AppleDouble offsets and bytes. Restoration by Finder is unverified.
* Read-only checks used raw HFS+ partitions extracted offline from the public [Rectangle 2.0.6 release](https://github.com/rxhanson/Rectangle/releases/tag/v2.0.6) and [Clipy 1.4.2 release](https://github.com/Clipy/Clipy/releases/tag/1.4.2). The scanner found 3 and 383 attribute records respectively. The Rectangle root FinderInfo and Clipy root com.apple.provenance bytes matched independent raw-record reads. Both samples were non-journaled. No third-party image is bundled. Direct DMG decoding is not part of WinHFS+.
* Physical USB browsing was verified. A generated Mac image passed fsck_hfs after clean unmount. Mac journal replay remains unverified. The manager and lab can write to new disposable image copies. It still has restricted catalog, journal and volume geometry requirements. Cloning a large image needs comparable free space and time. Physical drive access is read-only.
* This build targets HFS+ v4 (Mac OS Extended). APFS is a different filesystem. WinHFS+ recognizes its signature and does not mount it.

## Format references

The fork and tree layout follows [Apple TN1150](https://developer.apple.com/library/archive/technotes/tn/tn1150.html). The extended attribute structures follow the [Apple HFS format definitions](https://github.com/apple-oss-distributions/hfs/blob/main/core/hfs_format.h). The AppleDouble layout is based on [Apple's copyfile format](https://github.com/apple-oss-distributions/copyfile/blob/main/copyfile.c).

WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos, https://github.com/winfsp/winfsp
