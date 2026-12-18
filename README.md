<img align="left" src="Manager/WinHFSPlus.png" width="80" alt="">

# WinHFS+ 0.14 preview

**Mac drives in Windows Explorer** · Windows 11 x64

Mount clean, journaled HFS+ volumes read-only and copy files to Windows. Windows keeps control of exFAT and NTFS partitions on the same disk.

## Install on Windows 11 x64

[Download offline Setup](https://github.com/miron-p/WinHFSPlus/releases/download/v0.14.0-preview/WinHFSPlus-0.14-preview-Setup-x64.exe) or [get the portable ZIP](https://github.com/miron-p/WinHFSPlus/releases/download/v0.14.0-preview/WinHFSPlus-0.14-preview.zip). Finish active transfers and exit WinHFS+ from the tray before updating.

- Setup installs WinHFS+ for all users, adds a Start menu shortcut and includes the unmodified [WinFsp 2.2 installer](https://github.com/winfsp/winfsp/releases/tag/v2.2). Setup requests administrator privileges. It reuses compatible WinFsp 2.x installations starting at 2.1. Complete the WinFsp wizard if shown.
- Portable ZIP users install WinFsp separately. Extract the folder and launch WinHFSPlus.exe.
- Remove WinHFS+ through Settings > Apps > Installed apps. WinFsp stays installed for other applications.

This preview and its setup program are unsigned. The enclosed WinFsp MSI is digitally signed. Use trusted media and check the published SHA-256 file before running the downloads. WinHFS+ adds no service of its own.

WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos · [WinFsp repository](https://github.com/winfsp/winfsp)

![WinHFS+ Drive Manager with simulated HFS+ and exFAT partitions](Manager/DriveManager.png)

## Copy and verify or scan for unreadable files

On a read-only mount choose **Copy / scan**. Leave the root selected or pick an individual file or folder. Choose an existing local folder on another disk. Each new job gets a separate results directory. A resumed job reuses its data directory and adds a new report. Only include hidden items if you want to process them too. A skipped folder counts once, without traversing it.

- **Standard copy** (default) copies logical file contents and sets creation and last modification times on new files and folders. Folder dates are set after the children are copied. Explorer drag-and-drop uses Windows copy settings instead.
- **Archival copy** also saves [Mac metadata](Mac-metadata.md#archival-copy) including FinderInfo, tags, comments, resource forks, ownership, permissions and other extended attributes. Keep the entire results folder. This is a portable preservation format. A macOS restore tool is not included.
- **Preserve file hard links on NTFS** joins selected names that reference the same HFS+ file. Editing one linked name edits them all. Leave it off for independent files. Other destination filesystems get independent copies. Directory hard links and symbolic links are skipped.
- **Copy and verify** streams logical file data, hashes it with SHA-256, flushes a new temporary file, reopens it and verifies its size and digest before moving it into place. Failed transfers can retry twice. Use **Pause** to keep both verified files and the current partial copy. No existing destination file is replaced.
- **Resume copy** offers Full, Quick and Retry failed files only. See the options below.
- **Scan for unreadable files** reads every selected data fork without exporting files. A clean read does not prove that the original file is undamaged. A scan checks file contents only.
- **Open results** shows summary.txt, issues.txt, names.txt and manifest.jsonl. Reports contain private paths and file hashes. The manifest contains each exact catalog component and its parent ID. Hidden skips, unsupported items, failed reads and output errors are distinct. Failed directories may have uncounted descendants. Missing summary.txt means the job did not finish normally.
- Windows-incompatible names use a reserved ~h~ prefix and ~XXXX escapes for UTF-16 code units. A reserved device name has its first character escaped. Overlong names and collisions use ~h~# plus a catalog ID. See names.txt for the original spelling. Long destination paths can be redirected under LongNames. Journal files and HFS+ private directories remain internal. This is a display mapping, not a rename on disk.

## Check a copy without the Mac disk

Choose **Verify existing copy** in the manager and select the original WinHFS results folder containing job.json. This works with Standard and Archival jobs from 0.12 onward. The checker reads the latest report and hashes recorded file contents, metadata records and their binary streams. It does not write into the archive. Review missing, changed and unreadable files, metadata failures, incomplete jobs, unsupported items and hidden skips separately.

Keep the entire job folder, including checks.json and all Resume-* folders. Numbered 0.14 reports are selected by sequence. Older resume reports use their folder modification time. Reports made in 0.14 include checksums for the job and manifest. Older reports have only summary counts and individual hashes. This checks recorded bytes against a trusted inventory. It cannot prove the original selection was complete, detect unrelated extra files, verify hard link topology or authenticate an inventory replaced along with its checksums. Keep the originals.

## Resume a copy

On the same read-only volume, select **Copy / scan**, then **Resume copy**. Choose the original results folder. The source selection, visibility, archive and link settings are restored. 0.12 jobs resume as Standard. Each run creates a new report. Use a fresh job if the source changed.

- **Full resume** is the default. It compares all completed data with the source and checks partial bytes before appending. Use it if a prior report is missing or damaged.
- **Quick resume** checks the volume, catalog and content IDs, names, size, source dates and destination file identity and timestamps. It carries forward matching data hashes, checks archive metadata and validates partial bytes. Files without a saved identity, including legacy jobs, get a full comparison. Changes that preserve the checked fields can escape detection. Follow with **Verify existing copy**.
- **Retry failed files only** targets recorded file errors in a finished job. It carries previous successes and exclusions into the new manifest without rechecking those files. Use Full resume for unfinished jobs, failed folders or a new inventory. Existing conflicting files are kept.

## Monitor a transfer

**Estimate totals before starting** makes a preliminary catalog pass. It adds total files, percentage, estimated time left and a space check. The estimate counts logical file data and archival stream bytes still needed. Filesystem allocation, reports, JSON and inaccessible items may require more space. The estimate can take time on a large disk. With it off, copying starts directly and the app still shows speed, progress, counts, issues and initial free space.

Progress includes reading and verification. Speed averages source data read over elapsed transfer time. Quick matches and carried files do not count as freshly verified. **View issues** previews the first 20 problems. Read issues.txt for the full report. **Pause** keeps the dialog ready to resume. **Cancel** stops the transfer and closes the dialog while retaining partial files.

## Mount options

**Physical drives** stay read-only. Run as administrator, scan, then select Mount. Each HFS+ row has a **Hide Mac hidden files** checkbox, enabled by default. It filters names beginning with a dot and entries marked invisible in Finder. Press F5 in Explorer to refresh an open folder. Filtering affects listings only. It never deletes data or changes disk attributes. Journal internals and unsupported private metadata remain excluded.

**Image files** are available when running without administrator privileges. Select **Mount image...** and choose **Read-only** or **Read/write on a new copy (experimental)**. Use a trusted raw HFS+ .img, choose an unused output filename and allow enough space for a full copy. The writer opens the original read-only and refuses to overwrite an existing destination. Use Unmount before inspecting the result. To edit again, use the modified image as input to another new copy. No physical or automatic mount can enable writing.

[Mac round trip](https://github.com/miron-p/WinHFSPlus/actions/runs/50181680982) checked one fresh 128 MiB journaled volume. A Windows runner mounted a clone, wrote and moved a 700,123-byte file, deleted another file, unmounted, then reopened and verified the image. A Mac runner passed fsck_hfs -fn and compared file bytes after a read-only remount. Tests cover a clean unmount. Power loss, journal replay by macOS, larger real-world catalogs and physical writes remain unverified.

## Building from source

Run .\build.cmd on Windows 11 x64 with WinFsp installed. The build compiles the applications, runs the CLI and lab tests, then generates missing synthetic demo images locally. Existing images are left untouched.

## Explorer drive letters

When running as administrator, the manager registers its virtual drive letter with Windows Mount Manager so normal Explorer windows can see it. The letter can be visible across sessions. WinHFS+ requests read and execute permissions for the mounting account and SYSTEM. If Windows cannot assign the letter, the manager tries a temporary NTFS folder beside the application. Click Open to browse it.

A physical USB disk with a 1.8 TB HFS+ partition and a separate exFAT partition was mounted read-only and browsed in Explorer. The initial folder view can take time to populate on large drives. Sample files copied to Windows also matched their source SHA-256 hashes.

## Faster drive discovery

Drive Manager reads partition tables, checks the HFS+ header and clean journal, then follows B-tree indexes to the volume name. Scan drives displays the current stage and elapsed time. Cancel takes effect after a pending Windows device request returns. The optional --scan-usb startup switch performs one USB scan when already elevated. It does not enable automatic mounting.

Ready means the volume passed those initial checks. Folders and file metadata are loaded as you browse. An unreadable folder can still produce an error later. The manager does not check the whole filesystem or repair the drive. The writable lab still performs full validation.

## Mac files and large disks

The read-only driver resolves HFS+ overflow extents for data, resource and metadata forks. It reads FinderInfo, inline extended attributes, fork-backed attributes and attribute continuation records. It exposes compatible names as Windows named streams under their Mac names. Windows ACLs are separate. See [Mac metadata and large volume tests](Mac-metadata.md) for what was verified and the remaining limits.

Try the included metadata.img from PowerShell without connecting any disk.

    .\WinHFSPlus-CLI.exe metadata metadata.img '\Documents\Welcome.txt'
    .\WinHFSPlus-CLI.exe getattr metadata.img '\Documents\Welcome.txt' com.apple.ResourceFork resource.bin
    .\WinHFSPlus-CLI.exe mac-copy metadata.img '\Documents\Welcome.txt' Welcome.txt

The last command exports a regular file and an AppleDouble companion, ._Welcome.txt. Keep both files together on exFAT. This is an explicit single-file image export. Explorer does not automatically create a companion file.

## Experimental writes on image copies

The CLI and all physical mounts remain read-only. Double-click **WinHFSPlus-Lab.exe** to mount a new disposable copy of workspace.img. Open the drive letter shown in the console in Explorer, then create, resize, move, rename and delete test files and folders. Close all open files and press Enter in the lab console to unmount. Your copy remains beside the executable as Session-*.img. Each launch creates a fresh session.

See the [WinHFS+ Lab guide](Lab/README.md) for copy and resume commands, image limits and tests. No physical or auto-mounted volume has write support.

## Start the drive manager

Double-click **WinHFSPlus.exe**. The manager starts idle. It does not install a service, change login settings or scan physical disks at launch. Visibility is stored per Windows user under HKCU\\Software\\WinHFSPlus\\Visibility, keyed by volume identity, creation date and partition offset. Exact clones can share a preference. Other settings apply to this session only.

* **Run as admin** restarts the manager with a Windows elevation prompt. This is needed for raw disk reads. **Scan drives** checks already connected disks and leaves mounting up to you. Each partition has its own row. A blocked or unsupported volume is not mounted.
* **Auto-mount new drives** is off by default. Enable it before connecting a trusted disk. The manager checks for newly attached disks approximately every six seconds while running. The initial inventory records device identities without opening disks. **USB only** filters automatic arrivals, not manual scans. Turn it off to include other non-system drives. Existing disks are not automatically mounted. Manual unmount lasts until reconnection or a manual mount. If a device fails to appear, use Scan drives.
* **Use folders instead of letters** applies to future mounts. Use it if a drive letter assigned by an elevated process is invisible to Explorer. Each temporary folder has a unique WinHFSPlus- prefix beside the manager. The folder option requires a writable NTFS location. Click Open to browse it.
* Close the window to keep the silver drive with a green plus in the notification area (possibly under hidden icons). Double-click to restore. Right-click for drive actions and Exit WinHFS+. Unmounting one HFS+ volume leaves sibling partitions available. Exit asks before unmounting all WinHFS+ volumes. Unmount is not a hardware eject.
* Before disconnecting a mixed disk, finish file transfers on **every partition**, close open files, unmount all its WinHFS+ volumes, then use Windows safe removal for the whole disk.

## Mixed disks

Windows handles exFAT, NTFS and FAT partitions. WinHFS+ displays their signatures and, when reported by Windows, the assigned letter and an Open button. A label of “Managed by Windows” does not guarantee Windows assigned a letter. WinHFS+ does not format, assign letters to, mount or unmount those native partitions. The read-only indicator refers to WinHFS+ HFS+ access only. Windows may write to its own volumes.

WinHFS+ mounts readable HFS+ volumes individually. You can copy ordinary files from HFS+ to writable Windows storage including exFAT. This is not a full Mac backup. Ordinary Explorer copies to exFAT can lose resource forks and attributes. Use mac-copy for individual files from images. Mac permissions are not enforced. APFS, HFSX, encrypted and unrecognized partitions cannot be mounted. Filesystem labels are based on signatures and are not integrity checks.

The manager test used simulated arrivals and a mixed GPT image. It verified two independent live WinFsp mounts, rejection of writes, skipping the native partition, simulated Windows letter mapping, close to tray, restore, folder mode and removal. A physical USB test also verified the Windows exFAT drive letter remained available.

## Physical drives and USB storage from the command line

Use a backed-up disk. Cancel any Windows prompt to format, initialize or repair the Mac disk. Do not mount media that another filesystem driver, virtual machine or computer is writing to. WinHFS+ requests read access only and does not lock out other writers. It cannot provide hardware write protection.

Connect the disk. In **PowerShell as Administrator**, change to the directory containing WinHFSPlus-CLI.exe and run one of these commands.

    .\WinHFSPlus-CLI.exe scan
    .\WinHFSPlus-CLI.exe scan --usb

The first command includes USB, internal and other Windows disks. The second filters by the USB bus type reported by Windows. If a bridge reports another bus, use the full scan. Rerun after plugging or unplugging a disk. These commands do not auto-mount anything.

Each readable HFS+ candidate gets a suggested command. Check the disk number, size and volume name. Disk numbers can change after reconnection. For example, **only if your scan reports disk 1 and partition 2**, use

    .\WinHFSPlus-CLI.exe mount-disk 1 2 M:

Use an unused drive letter. In Explorer, open M:\ and copy files out. If the letter is invisible in a non-elevated Explorer session, press Enter to unmount, then use the folder option from the same administrator terminal.

    .\WinHFSPlus-CLI.exe mount-disk 1 2 folder

Open the temporary WinHFSPlus-Mount folder beside WinHFSPlus-CLI.exe in Explorer. This option requires a local writable NTFS directory and an unused folder name. Close files and Explorer tabs, press Enter in the mounting terminal, then use Windows safe removal before disconnecting USB media.

## Detection limits

* System, boot, offline and empty disks are skipped. The physical reader requests GENERIC_READ only. It rechecks disk size, scans on the opened handle and bounds the volume to its partition. Windows administrator rights are normally required for physical reads.
* Supported layouts include primary GPT with header and entry CRCs, primary MBR, Apple Partition Map and raw HFS+ at disk offset zero (partition 0). Use the partition index emitted by WinHFS+. No extended MBR chain, backup GPT recovery, HFS wrapper, RAID reconstruction or CoreStorage decoding. Logical sector sizes are 512 or 4096 bytes.
* Detection checks the HFS+ v4 header, clean flag, internal journal if present and readable catalog. A blocked candidate cannot be mounted. Do not disable journaling or clear dirty flags to bypass a rejection.
* On the development computer the scanner identified and excluded the Windows NVMe device. A later physical USB test verified read-only access to the root and a subfolder. Synthetic tests cover partition layouts and malformed tables. Live WinFsp tests used the same aligned read path on demo-gpt.img, with both a drive letter and a folder. The extracted file hash matched and Windows denied write access.

## Test without hardware

Run in a regular PowerShell terminal. The partitioned demo uses synthetic 4096-byte sectors. It contains only the structures needed to test WinHFS+. Do not attach it through Disk Management or other filesystem drivers.

    .\WinHFSPlus-CLI.exe scan-image .\demo-gpt.img 4096
    .\WinHFSPlus-CLI.exe mount-partition .\demo-gpt.img 4096 2 M:

Press Enter to unmount. For raw image testing, run the following commands.

    .\WinHFSPlus-CLI.exe test
    .\WinHFSPlus-CLI.exe list .\demo.img
    .\WinHFSPlus-CLI.exe extract .\demo.img '\Docs\Café.txt' .\sample.bin

The generated demo is a minimal synthetic parser fixture. Its sample file contains 511 zero bytes followed by !hello. The fixture lacks a complete allocation bitmap and other filesystem structures. Only use it with WinHFS+. Extraction creates a new file, refuses overwrite and may leave partial output on an I/O failure.

## Explorer preview

Install the signed x64 runtime from [WinFsp releases](https://github.com/winfsp/winfsp/releases) (2.1 or compatible later 2.x). Use a normal, non-elevated terminal in the same login session as Explorer. Choose an unused drive letter.

    .\WinHFSPlus-CLI.exe mount .\demo.img M:

Open M: in Explorer. Close all windows accessing the drive and press Enter in the terminal to unmount. Substitute a raw HFS+ partition image for demo.img. An optional final argument specifies the HFS+ volume start in decimal bytes for list, extract and mount. For example, if the partition starts at byte 1048576, run

    .\WinHFSPlus-CLI.exe list .\disk.img 1048576

The program reads the HFS+ header 1024 bytes after that start. Use scan-image and mount-partition for partitioned images. Compressed DMGs are unsupported.

## Read-only manager and CLI scope

* Only clean HFS+ v4 volumes. Journaled images must have an internal journal with a valid header checksum and no outstanding transactions. These are preliminary checks, not a filesystem consistency check. No replay or writes.
* Read-only Explorer access and copying support decmpfs types 3/4 (zlib), 7/8 (LZVN) and 9/10 (stored). Other compression types, including LZFSE, are unsupported. Check issues.txt before relying on an archive. The experimental editor refuses compressed and hard-linked files.
* No HFSX, APFS, encryption, directory hard link or symlink traversal. The extents tree must fit its own initial extents. Unsupported records may be hidden or inaccessible. Windows case folding and normalization can differ from macOS. Windows-incompatible names and collisions receive aliases on read-only mounts. The experimental writer refuses images requiring aliases.
* The old fixed catalog counts were removed. Read-only mounts retain at most 256 recent folder listings and target 200,000 cached entries. A single larger folder, active enumerations, overflow extents and open handles can require additional memory. External attribute lookup caches are cleared after 4,096 entries. Very large folders can still take time. Offline list and lab commands still load the full catalog. Do not rely on this preview for backups or data recovery.
* Tests include synthetic structures, direct WinFsp callbacks and CLI extraction. Windows 11 Explorer displayed the demo root and Docs folder contents with WinFsp 2.2.26323. The mounted file matched the extracted file by SHA-256. Version 0.2 uses file-specific read and execute permissions to fix access denied on mount. Read-only metadata checks also used raw HFS+ partitions extracted from two public Mac release images.
* Further testing should cover more Mac volumes and recovery after interrupted writes.

## Rebuild and license

To package the GUI after building it, run installer/build.ps1 from PowerShell with -Compiler pointing to NSIS 3.13 makensis.exe and -WinFspMsi pointing to the signed winfsp-2.2.26323.msi from the release linked above. Choose a fresh -Output directory. The script checks the MSI hash and signer before building. Use -TestOnly to generate a separate, non-elevated extraction test that skips MSI execution, registry writes and shortcuts.

Run .\build.cmd to build the GUI, CLI and isolated lab on Windows x64 with the .NET Framework 4.x compiler. The script compiles all sources and runs the tests. No package restore required. The executable's file version 2.1 identifies the embedded binding ABI.

WinHFS+ is released under GPL-3.0-only. The GPL text is included in vendor/License.txt. WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos, https://github.com/winfsp/winfsp

The vendor directory contains WinFsp v2.1 managed sources from commit ddca7bd5481857a65ba552f643b8776fd070836f, modified for WinHFS+ on 2026-12-17. Interop.cs uses the uint enum spelling for compiler compatibility and loads the native DLL only from the registered installation. FileSystemHost.cs sets the read-only volume flag except for the dedicated LabMount and TreeHost in WRITE_LAB builds. See [Apple TN1150](https://developer.apple.com/library/archive/technotes/tn/tn1150.html) for the disk format.


