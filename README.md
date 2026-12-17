# MapleFS 0.9 for Windows 11 x64

Read-only WinFsp preview for trusted HFS+ media. This unsigned build includes the source. WinFsp 2.1 or later in the 2.x series is required for mounts. No service is added by MapleFS.

## Building from source

Run .\build.cmd on Windows 11 x64 with WinFsp installed. The build compiles the applications, runs the CLI and lab tests, then generates missing synthetic demo images locally. Existing images are left untouched.

## Explorer drive letters

When running as administrator, the manager registers its virtual drive letter with Windows Mount Manager so normal Explorer windows can see it. The letter can be visible across sessions. MapleFS requests read and execute permissions for the mounting account and SYSTEM. If Windows cannot assign the letter, the manager tries a temporary NTFS folder beside the application. Click Open to browse it.

A physical USB disk with a 1.8 TB HFS+ partition and a separate exFAT partition was mounted read-only and browsed in Explorer. The initial folder view can take time to populate on large drives. Sample files copied to Windows also matched their source SHA-256 hashes.

## Faster drive discovery

Drive Manager reads partition tables, checks the HFS+ header and clean journal, then follows B-tree indexes to the volume name. Scan drives displays the current stage and elapsed time. Cancel takes effect after a pending Windows device request returns. The optional --scan-usb startup switch performs one USB scan when already elevated. It does not enable automatic mounting.

Ready means the volume passed those initial checks. Folders and file metadata are loaded as you browse. An unreadable folder can still produce an error later. The manager does not check the whole filesystem or repair the drive. The writable lab still performs full validation.

## Mac files and large disks

The read-only driver resolves HFS+ overflow extents for data, resource and metadata forks. It reads FinderInfo, inline extended attributes, fork-backed attributes and attribute continuation records. It exposes compatible names as Windows named streams under their Mac names. Windows ACLs are separate. See [Mac metadata and large volume tests](Mac-metadata.md) for what was verified and the remaining limits.

Try the included metadata.img from PowerShell without connecting any disk.

    .\MapleFS.exe metadata metadata.img '\Documents\Welcome.txt'
    .\MapleFS.exe getattr metadata.img '\Documents\Welcome.txt' com.apple.ResourceFork resource.bin
    .\MapleFS.exe mac-copy metadata.img '\Documents\Welcome.txt' Welcome.txt

The last command exports a regular file and an AppleDouble companion, ._Welcome.txt. Keep both files together on exFAT. This is an explicit single-file image export. Explorer does not automatically create a companion file.

## Experimental writes on image copies

The graphical manager and MapleFS.exe remain read-only. Double-click **MapleFS-Lab.exe** to mount a new disposable copy of workspace.img. Open the drive letter shown in the console in Explorer, then create, resize, move, rename and delete test files and folders. Close all open files and press Enter in the lab console to unmount. Your copy remains beside the executable as Session-*.img. Each launch creates a fresh session.

See the [MapleFS Lab guide](Lab/README.md) for copy and resume commands, image limits and tests. No physical or auto-mounted volume has write support.

## Start the drive manager

Double-click **MapleFS-Manager.exe**. The manager starts idle. It does not install a service, change login settings or scan physical disks at launch. Settings apply to this session only.

* **Load demo** lists a synthetic GPT disk with Work (HFS+), an exFAT signature, and Home (HFS+). Click Mount beside either HFS+ volume, then Open. You can mount both at once. No admin rights are required for this demo. The exFAT entry is a detection fixture, not a usable Windows volume. Never attach these fixtures through Disk Management.
* **Run as admin** restarts the manager with a Windows elevation prompt. This is needed for raw disk reads. Unmount the demo first. **Scan drives** checks already connected disks and leaves mounting up to you. Each partition has its own row. A blocked or unsupported volume is not mounted.
* **Auto-mount new drives** is off by default. Enable it before connecting a trusted disk. The manager checks for newly attached disks approximately every six seconds while running. The initial inventory records device identities without opening disks. **USB only** filters automatic arrivals, not manual scans. Turn it off to include other non-system drives. Existing disks are not automatically mounted. Manual unmount lasts until reconnection or a manual mount. If a device fails to appear, use Scan drives.
* **Use folders instead of letters** applies to future mounts. Use it if a drive letter assigned by an elevated process is invisible to Explorer. Each temporary folder has a unique Maple- prefix beside the manager. The folder option requires a writable NTFS location. Click Open to browse it.
* Close the window to keep the green maple leaf in the notification area (possibly under hidden icons). Double-click to restore. Right-click for drive actions and Exit MapleFS. Unmounting one HFS+ volume leaves sibling partitions available. Exit asks before unmounting all MapleFS volumes. Unmount is not a hardware eject.
* Before disconnecting a mixed disk, finish file transfers on **every partition**, close open files, unmount all its MapleFS volumes, then use Windows safe removal for the whole disk.

## Mixed disks

Windows handles exFAT, NTFS and FAT partitions. MapleFS displays their signatures and, when reported by Windows, the assigned letter and an Open button. A label of “Managed by Windows” does not guarantee Windows assigned a letter. MapleFS does not format, assign letters to, mount or unmount those native partitions. The read-only indicator refers to MapleFS HFS+ access only. Windows may write to its own volumes.

MapleFS mounts readable HFS+ volumes individually. You can copy ordinary files from HFS+ to writable Windows storage including exFAT. This is not a full Mac backup. Ordinary Explorer copies to exFAT can lose resource forks and attributes. Use mac-copy for individual files from images. Mac permissions are not enforced. APFS, HFSX, encrypted and unrecognized partitions cannot be mounted. Filesystem labels are based on signatures and are not integrity checks.

The manager test used simulated arrivals and a mixed GPT image. It verified two independent live WinFsp mounts, rejection of writes, skipping the native partition, simulated Windows letter mapping, close to tray, restore, folder mode and removal. A physical USB test also verified the Windows exFAT drive letter remained available.

## Physical drives and USB storage from the command line

Use a backed-up disk. Cancel any Windows prompt to format, initialize or repair the Mac disk. Do not mount media that another filesystem driver, virtual machine or computer is writing to. MapleFS requests read access only and does not lock out other writers. It cannot provide hardware write protection.

Connect the disk. In **PowerShell as Administrator**, change to the directory containing MapleFS.exe and run one of these commands.

    .\MapleFS.exe scan
    .\MapleFS.exe scan --usb

The first command includes USB, internal and other Windows disks. The second filters by the USB bus type reported by Windows. If a bridge reports another bus, use the full scan. Rerun after plugging or unplugging a disk. These commands do not auto-mount anything.

Each readable HFS+ candidate gets a suggested command. Check the disk number, size and volume name. Disk numbers can change after reconnection. For example, **only if your scan reports disk 1 and partition 2**, use

    .\MapleFS.exe mount-disk 1 2 M:

Use an unused drive letter. In Explorer, open M:\ and copy files out. If the letter is invisible in a non-elevated Explorer session, press Enter to unmount, then use the folder option from the same administrator terminal.

    .\MapleFS.exe mount-disk 1 2 folder

Open the temporary MapleFS-Mount folder beside MapleFS.exe in Explorer. This option requires a local writable NTFS directory and an unused folder name. Close files and Explorer tabs, press Enter in the mounting terminal, then use Windows safe removal before disconnecting USB media.

## Detection limits

* System, boot, offline and empty disks are skipped. The physical reader requests GENERIC_READ only. It rechecks disk size, scans on the opened handle and bounds the volume to its partition. Windows administrator rights are normally required for physical reads.
* Supported layouts include primary GPT with header and entry CRCs, primary MBR, Apple Partition Map and raw HFS+ at disk offset zero (partition 0). Use the partition index emitted by MapleFS. No extended MBR chain, backup GPT recovery, HFS wrapper, RAID reconstruction or CoreStorage decoding. Logical sector sizes are 512 or 4096 bytes.
* Detection checks the HFS+ v4 header, clean flag, internal journal if present and readable catalog. A blocked candidate cannot be mounted. Do not disable journaling or clear dirty flags to bypass a rejection.
* On the development computer the scanner identified and excluded the Windows NVMe device. A later physical USB test verified read-only access to the root and a subfolder. Synthetic tests cover partition layouts and malformed tables. Live WinFsp tests used the same aligned read path on demo-gpt.img, with both a drive letter and a folder. The extracted file hash matched and Windows denied write access.

## Test without hardware

Run in a regular PowerShell terminal. The partitioned demo uses synthetic 4096-byte sectors. It contains only the structures needed to test MapleFS. Do not attach it through Disk Management or other filesystem drivers.

    .\MapleFS.exe scan-image .\demo-gpt.img 4096
    .\MapleFS.exe mount-partition .\demo-gpt.img 4096 2 M:

Press Enter to unmount. For raw image testing, run the following commands.

    .\MapleFS.exe test
    .\MapleFS.exe list .\demo.img
    .\MapleFS.exe extract .\demo.img '\Docs\Café.txt' .\sample.bin

The generated demo is a minimal synthetic parser fixture. Its sample file contains 511 zero bytes followed by !hello. The fixture lacks a complete allocation bitmap and other filesystem structures. Only use it with MapleFS. Extraction creates a new file, refuses overwrite and may leave partial output on an I/O failure.

## Explorer preview

Install the signed x64 runtime from [WinFsp releases](https://github.com/winfsp/winfsp/releases) (2.1 or compatible later 2.x). Use a normal, non-elevated terminal in the same login session as Explorer. Choose an unused drive letter.

    .\MapleFS.exe mount .\demo.img M:

Open M: in Explorer. Close all windows accessing the drive and press Enter in the terminal to unmount. Substitute a raw HFS+ partition image for demo.img. An optional final argument specifies the HFS+ volume start in decimal bytes for list, extract and mount. For example, if the partition starts at byte 1048576, run

    .\MapleFS.exe list .\disk.img 1048576

The program reads the HFS+ header 1024 bytes after that start. Use scan-image and mount-partition for partitioned images. Compressed DMGs are unsupported.

## Read-only manager and CLI scope

* Only clean HFS+ v4 volumes. Journaled images must have an internal journal with a valid header checksum and no outstanding transactions. These are preliminary checks, not a filesystem consistency check. No replay or writes.
* No HFSX, APFS, encryption, transparent Mac compression, hard link resolution or symlink traversal. The extents tree must fit its own initial extents. Unsupported records may be hidden or inaccessible. Windows case folding and normalization can differ from macOS. Name collisions stop loading.
* The old fixed catalog counts were removed. Read-only mounts cache visited folders and metadata in memory. Very large folders can still take time. Offline list and lab commands still load the full catalog. Do not rely on this preview for backups or data recovery.
* Tests include synthetic structures, direct WinFsp callbacks and CLI extraction. Windows 11 Explorer displayed the demo root and Docs folder contents with WinFsp 2.2.26323. The mounted file matched the extracted file by SHA-256. Version 0.2 uses file-specific read and execute permissions to fix access denied on mount. Read-only metadata checks also used raw HFS+ partitions extracted from two public Mac release images.
* Next milestones include more real Mac test volumes, physical USB testing and independent macOS validation of the experimental writer.

## Rebuild and license

Run .\build.cmd to build the GUI, CLI and isolated lab on Windows x64 with the .NET Framework 4.x compiler. The script compiles all sources and runs the tests. No package restore required. The executable's file version 2.1 identifies the embedded binding ABI.

MapleFS is released under GPL-3.0-only. The GPL text is included in vendor/License.txt. WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos, https://github.com/winfsp/winfsp

The vendor directory contains WinFsp v2.1 managed sources from commit ddca7bd5481857a65ba552f643b8776fd070836f, modified for MapleFS on 2026-12-17. Interop.cs uses the uint enum spelling for compiler compatibility and loads the native DLL only from the registered installation. FileSystemHost.cs sets the read-only volume flag except for the dedicated LabMount and TreeHost in WRITE_LAB builds. See [Apple TN1150](https://developer.apple.com/library/archive/technotes/tn/tn1150.html) for the disk format.


