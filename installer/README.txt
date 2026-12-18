WinHFS+ 0.14 preview for Windows 11 x64
Unsigned preview. Offline Setup includes the official signed WinFsp 2.2 installer.
It reuses WinFsp 2.1 or newer in the 2.x series. Portable ZIP users must install
WinFsp separately from https://github.com/winfsp/winfsp/releases/tag/v2.2.
Setup adds a Start menu shortcut. Uninstall through Settings > Apps > Installed apps.
WinFsp is shared and remains installed after removing WinHFS+.

Finish transfers and exit the old manager from its tray menu before switching versions.
Run as administrator, select Scan drives, then Mount. Physical HFS+ drives remain read-only.
Choose Copy / scan on the mounted row. Select a file or folder or leave the drive root selected.
Use a local destination on another physical disk and allow sufficient space.

Standard copy preserves logical contents, creation dates and modification dates.
Archival copy adds verified JSON and binary sidecars in Metadata for FinderInfo,
resource forks, tags, comments, timestamps, permissions and extended attributes.
Keep the entire results folder. See Mac-metadata.md for the format and limitations.
Windows does not apply Mac permissions. An automatic Mac restore tool is not included.

Preserve file hard links on NTFS is optional. Edits affect all linked names.
Leave it off for independent copies. Other destination filesystems get independent files.
File hard links and decmpfs types 3, 4, 7, 8, 9 and 10 are supported. LZFSE, directory
hard links and symlinks are unsupported. Review issues.txt before relying on any copy.
For these features use Copy / scan in WinHFS+.

Check a copy without the Mac disk

Choose Verify existing copy in the manager and select the original WinHFS results folder containing job.json. This works with Standard and Archival jobs from 0.12 onward. The checker reads the latest report and hashes recorded file contents, metadata records and their binary streams. It does not write into the archive. Review missing, changed and unreadable files, metadata failures, incomplete jobs, unsupported items and hidden skips separately.

Keep the entire job folder, including checks.json and all Resume-* folders. Numbered 0.14 reports are selected by sequence. Older resume reports use their folder modification time. Reports made in 0.14 include checksums for the job and manifest. Older reports have only summary counts and individual hashes. This checks recorded bytes against a trusted inventory. It cannot prove the original selection was complete, detect unrelated extra files, verify hard link topology or authenticate an inventory replaced along with its checksums. Keep the originals.

Resume a copy

On the same read-only volume, select Copy / scan, then Resume copy. Choose the original results folder. The source selection, visibility, archive and link settings are restored. 0.12 jobs resume as Standard. Each run creates a new report. Use a fresh job if the source changed.

- Full resume is the default. It compares all completed data with the source and checks partial bytes before appending. Use it if a prior report is missing or damaged.
- Quick resume checks the volume, catalog and content IDs, names, size, source dates and destination file identity and timestamps. It carries forward matching data hashes, checks archive metadata and validates partial bytes. Files without a saved identity, including legacy jobs, get a full comparison. Changes that preserve the checked fields can escape detection. Follow with Verify existing copy.
- Retry failed files only targets recorded file errors in a finished job. It carries previous successes and exclusions into the new manifest without rechecking those files. Use Full resume for unfinished jobs, failed folders or a new inventory. Existing conflicting files are kept.

Monitor a transfer

Estimate totals before starting makes a preliminary catalog pass. It adds total files, percentage, estimated time left and a space check. The estimate counts logical file data and archival stream bytes still needed. Filesystem allocation, reports, JSON and inaccessible items may require more space. The estimate can take time on a large disk. With it off, copying starts directly and the app still shows speed, progress, counts, issues and initial free space.

Progress includes reading and verification. Speed averages source data read over elapsed transfer time. Quick matches and carried files do not count as freshly verified. View issues previews the first 20 problems. Read issues.txt for the full report. Pause keeps the dialog ready to resume. Cancel stops the transfer and closes the dialog while retaining partial files.

Copy and verify checks SHA-256 after reopening each new file. Scan for unreadable files
reads each file and records its hash without creating data copies. Both modes can retry
transient file errors twice. Click Open results after completion. Reports are private.
- summary.txt lists totals. A missing summary indicates an incomplete run.
- issues.txt lists unsupported files, read errors and output or verification problems.
- names.txt maps Windows aliases and shortened paths back to the original Mac names.
- manifest.jsonl contains file-by-file statuses, hashes and source names.
- Data contains verified files. LongNames holds files redirected from long paths.

Skipped or blocked folders count once. Their contents are not counted. A readable file can still have pre-existing damage. Keep your originals.
Choose Include Mac hidden files and folders to process dotfiles and Finder-invisible entries.
The journal and internal HFS+ private directories remain excluded.

To try experimental image writes, run without elevation. Only new disposable copies of
supported raw .img files can be writable. Do not write modified images back to a real drive.

Source in WinHFSPlus-0.14-preview-source.zip, GPL-3.0-only (LICENSE).
WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos
https://github.com/winfsp/winfsp (License.txt)
