// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.IO;
using System.Linq;
using System.Text;

namespace Simple;

internal sealed record VhdActiveSavLocation(
    string VhdPath,
    string PackageName,
    uint InodeNumber,
    long FileSize,
    byte[] FileBytes);

/// <summary>
/// Pure C# offline reader & safe in-place writer for Active.sav inside GameLoop Beta v7.0's data.vhd (ext4).
/// - STRICTLY requires GameLoop / VM / PUBG to be completely closed before accessing data.vhd.
/// - Opens data.vhd with FileShare.None when writing so no concurrent VM access is possible.
/// - Only writes in-place to existing already-allocated ext4 data blocks of identical file length,
///   preserving all ext4 metadata, checksums, inodes, extents, and VHD BAT tables untouched.
/// - Zero ADB, zero root, zero Android Settings boot, zero external tools.
/// </summary>
internal static class GameLoopVhdExt4Bridge
{
    private static readonly string[] PubgPackages =
    [
        "com.tencent.ig",
        "com.pubg.krmobile",
        "com.vng.pubgmobile",
        "com.rekoo.pubgm",
        "com.pubg.imobile"
    ];

    public static string? FindDataVhdPath(string? gameLoopRoot)
    {
        if (string.IsNullOrWhiteSpace(gameLoopRoot)) return null;
        var imageDir = Path.Combine(gameLoopRoot, "Image");
        if (!Directory.Exists(imageDir)) return null;

        var direct = Path.Combine(imageDir, "data.vhd");
        if (File.Exists(direct) && new FileInfo(direct).Length > 128L * 1024 * 1024)
            return direct;

        try
        {
            return Directory.EnumerateFiles(imageDir, "data.vhd", SearchOption.AllDirectories)
                .OrderByDescending(f => new FileInfo(f).Length)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    public static bool TryReadActiveSav(string? gameLoopRoot, out VhdActiveSavLocation? location, out string error) =>
        TryReadPubgRelativeFile(gameLoopRoot, "Saved/SaveGames/Active.sav", out location, out error);

    public static bool TryReadUserCustomIni(string? gameLoopRoot, out VhdActiveSavLocation? location, out string error) =>
        TryReadPubgRelativeFile(gameLoopRoot, "Saved/Config/Android/UserCustom.ini", out location, out error);

    public static bool TryReadPubgRelativeFile(string? gameLoopRoot, string subPathAfterShadowTracker, out VhdActiveSavLocation? location, out string error)
    {
        location = null;
        error = "";

        if (IsAnyVmOrGameRunning(out var runningReason))
        {
            error = $"Close GameLoop completely first ({runningReason}) using Power (⏻) → Close TAC Safely before accessing data.vhd.";
            return false;
        }

        var vhdPath = FindDataVhdPath(gameLoopRoot);
        if (vhdPath is null)
        {
            error = "GameLoop Beta data.vhd was not found in Image\\data.vhd.";
            return false;
        }

        try
        {
            using var vhd = new VhdDisk(vhdPath, writable: false);
            var ext4 = new Ext4Volume(vhd);
            foreach (var pkg in PubgPackages)
            {
                var relPath = $"media/0/Android/data/{pkg}/files/UE4Game/ShadowTrackerExtra/ShadowTrackerExtra/{subPathAfterShadowTracker}";
                if (ext4.TryResolveFile(relPath, out var inodeNum, out var fileSize, out var extents))
                {
                    if (fileSize is < 16 or > 4 * 1024 * 1024)
                        continue;

                    var data = ext4.ReadFileBytes(fileSize, extents);
                    location = new VhdActiveSavLocation(vhdPath, pkg, inodeNum, fileSize, data);
                    return true;
                }
            }

            error = $"{Path.GetFileName(subPathAfterShadowTracker)} was not found inside data.vhd (open PUBG once, then close GameLoop completely and try again).";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Could not read data.vhd: {ex.Message}";
            return false;
        }
    }

    public static bool TryWriteActiveSavInPlace(string? gameLoopRoot, string expectedPackage, byte[] newBytes, out string error)
    {
        if (newBytes.Length < 32 || newBytes[0] != (byte)'G' || newBytes[1] != (byte)'V' || newBytes[2] != (byte)'A' || newBytes[3] != (byte)'S')
        {
            error = "Refused to write: invalid Active.sav GVAS header.";
            return false;
        }
        return TryWritePubgRelativeFileInPlace(gameLoopRoot, expectedPackage, "Saved/SaveGames/Active.sav", newBytes, out error);
    }

    public static bool TryWriteUserCustomIniInPlace(string? gameLoopRoot, string expectedPackage, byte[] newBytes, out string error)
    {
        if (newBytes.Length < 16)
        {
            error = "Refused to write: invalid UserCustom.ini header.";
            return false;
        }
        var sample = Encoding.ASCII.GetString(newBytes, 0, Math.Min(65536, newBytes.Length));
        bool hasSection = sample.Contains("[UserCustom", StringComparison.OrdinalIgnoreCase)
            || sample.Contains("[BackUp DeviceProfile]", StringComparison.OrdinalIgnoreCase);
        if (!hasSection || !sample.Contains("+CVars=", StringComparison.Ordinal))
        {
            error = "Refused to write: invalid UserCustom.ini header.";
            return false;
        }
        return TryWritePubgRelativeFileInPlace(gameLoopRoot, expectedPackage, "Saved/Config/Android/UserCustom.ini", newBytes, out error);
    }

    public static bool TryWritePubgRelativeFileInPlace(string? gameLoopRoot, string expectedPackage, string subPathAfterShadowTracker, byte[] newBytes, out string error)
    {
        error = "";

        if (IsAnyVmOrGameRunning(out var runningReason))
        {
            error = $"Close GameLoop completely first ({runningReason}) using Power (⏻) → Close TAC Safely before writing data.vhd.";
            return false;
        }

        var vhdPath = FindDataVhdPath(gameLoopRoot);
        if (vhdPath is null)
        {
            error = "GameLoop Beta data.vhd was not found.";
            return false;
        }

        try
        {
            using var vhd = new VhdDisk(vhdPath, writable: true);
            var ext4 = new Ext4Volume(vhd);
            var relPath = $"media/0/Android/data/{expectedPackage}/files/UE4Game/ShadowTrackerExtra/ShadowTrackerExtra/{subPathAfterShadowTracker}";
            if (!ext4.TryResolveFile(relPath, out _, out var existingSize, out var extents))
            {
                error = $"{Path.GetFileName(subPathAfterShadowTracker)} for {expectedPackage} was not found inside data.vhd.";
                return false;
            }

            if (existingSize != newBytes.Length)
            {
                error = $"Size mismatch (disk={existingSize} bytes, input={newBytes.Length} bytes). Safe in-place write requires exact same file size.";
                return false;
            }

            if (IsAnyVmOrGameRunning(out runningReason))
            {
                error = $"Aborted safely: GameLoop started ({runningReason}) before write.";
                return false;
            }

            ext4.WriteFileBytesInPlace(newBytes, extents);
            vhd.FlushToDisk();
            return true;
        }
        catch (IOException ex)
        {
            error = $"data.vhd is currently locked by another process ({ex.Message}). Close GameLoop completely first.";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Could not write {Path.GetFileName(subPathAfterShadowTracker)} into data.vhd: {ex.Message}";
            return false;
        }
    }

    public static bool IsAnyVmOrGameRunning(out string reason)
    {
        if (GameLoopAdbVerifier.IsPubgOrGameSessionRunning(out reason))
            return true;
        if (GameLoopSettingsBridge.IsGameLoopRunning(out var proc))
        {
            reason = $"{proc} is running";
            return true;
        }
        if (GameLoopAdbVerifier.IsVmBooted())
        {
            reason = "Android VM is running";
            return true;
        }
        reason = "";
        return false;
    }

    private sealed class VhdDisk : IDisposable
    {
        private readonly FileStream _fs;
        private readonly int _diskType; // 2 = Fixed, 3 = Dynamic
        private readonly uint _blockSize;
        private readonly uint _bitmapSize;
        private readonly uint[] _bat = [];

        public VhdDisk(string path, bool writable)
        {
            _fs = new FileStream(
                path,
                FileMode.Open,
                writable ? FileAccess.ReadWrite : FileAccess.Read,
                writable ? FileShare.None : FileShare.ReadWrite);

            if (_fs.Length < 1024)
                throw new InvalidDataException("Invalid VHD file (too small).");

            var footer = new byte[512];
            _fs.Seek(_fs.Length - 512, SeekOrigin.Begin);
            ReadExact(_fs, footer, 0, 512);

            var cookie = Encoding.ASCII.GetString(footer, 0, 8);
            if (cookie != "conectix")
                throw new InvalidDataException($"Unsupported VHD cookie '{cookie}'.");

            _diskType = (int)Be32(footer, 60);
            if (_diskType == 2)
                return;

            if (_diskType != 3)
                throw new InvalidDataException($"Unsupported VHD disk type {_diskType} (expected Fixed=2 or Dynamic=3).");

            var dynOffset = (long)Be64(footer, 16);
            var dyn = new byte[1024];
            _fs.Seek(dynOffset, SeekOrigin.Begin);
            ReadExact(_fs, dyn, 0, 1024);

            var dynCookie = Encoding.ASCII.GetString(dyn, 0, 8);
            if (dynCookie != "cxsparse")
                throw new InvalidDataException($"Invalid Dynamic VHD header '{dynCookie}'.");

            var tableOffset = (long)Be64(dyn, 16);
            var maxEntries = Be32(dyn, 28);
            _blockSize = Be32(dyn, 32);
            var sectorsPerBlock = _blockSize / 512;
            var rawBitmap = (sectorsPerBlock + 7) / 8;
            _bitmapSize = ((rawBitmap + 511) / 512) * 512;

            var batBytes = new byte[maxEntries * 4];
            _fs.Seek(tableOffset, SeekOrigin.Begin);
            ReadExact(_fs, batBytes, 0, batBytes.Length);
            _bat = new uint[maxEntries];
            for (int i = 0; i < maxEntries; i++)
                _bat[i] = Be32(batBytes, i * 4);
        }

        public byte[] ReadVirtual(long vOffset, int count)
        {
            var result = new byte[count];
            if (_diskType == 2)
            {
                _fs.Seek(vOffset, SeekOrigin.Begin);
                ReadExact(_fs, result, 0, count);
                return result;
            }

            int done = 0;
            while (done < count)
            {
                long pos = vOffset + done;
                long blkIdx = pos / _blockSize;
                int blkOff = (int)(pos % _blockSize);
                int chunk = Math.Min(count - done, (int)_blockSize - blkOff);
                if (blkIdx >= 0 && blkIdx < _bat.Length && _bat[blkIdx] != 0xFFFFFFFFu)
                {
                    long phys = (long)_bat[blkIdx] * 512L + _bitmapSize + blkOff;
                    _fs.Seek(phys, SeekOrigin.Begin);
                    ReadExact(_fs, result, done, chunk);
                }
                done += chunk;
            }
            return result;
        }

        public void WriteVirtualInPlace(long vOffset, byte[] data, int srcOffset, int count)
        {
            if (_diskType == 2)
            {
                _fs.Seek(vOffset, SeekOrigin.Begin);
                _fs.Write(data, srcOffset, count);
                return;
            }

            int done = 0;
            while (done < count)
            {
                long pos = vOffset + done;
                long blkIdx = pos / _blockSize;
                int blkOff = (int)(pos % _blockSize);
                int chunk = Math.Min(count - done, (int)_blockSize - blkOff);
                if (blkIdx < 0 || blkIdx >= _bat.Length || _bat[blkIdx] == 0xFFFFFFFFu)
                    throw new InvalidOperationException("Target VHD block is sparse/unallocated — refusing to allocate new VHD blocks.");

                long phys = (long)_bat[blkIdx] * 512L + _bitmapSize + blkOff;
                _fs.Seek(phys, SeekOrigin.Begin);
                _fs.Write(data, srcOffset + done, chunk);
                done += chunk;
            }
        }

        public void FlushToDisk() => _fs.Flush(flushToDisk: true);
        public void Dispose() => _fs.Dispose();

        private static void ReadExact(FileStream fs, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = fs.Read(buf, offset + total, count - total);
                if (r <= 0) break;
                total += r;
            }
        }
    }

    private sealed class Ext4Volume
    {
        private readonly VhdDisk _vhd;
        private readonly long _partOffset;
        private readonly int _blockSize;
        private readonly uint _inodesPerGroup;
        private readonly int _inodeSize;
        private readonly int _descSize;
        private readonly long _gdtOffset;

        public Ext4Volume(VhdDisk vhd)
        {
            _vhd = vhd;
            _partOffset = FindExt4PartitionOffset(vhd);
            if (_partOffset < 0)
                throw new InvalidDataException("No ext4 filesystem found inside data.vhd.");

            var sb = _vhd.ReadVirtual(_partOffset + 1024, 1024);
            _blockSize = 1024 << (int)Le32(sb, 0x18);
            _inodesPerGroup = Le32(sb, 0x28);
            _inodeSize = Le16(sb, 0x58);
            var incompat = Le32(sb, 0x60);
            _descSize = ((incompat & 0x80) != 0 && Le16(sb, 0xFE) >= 64) ? Le16(sb, 0xFE) : 32;
            _gdtOffset = _partOffset + (_blockSize == 1024 ? 2048 : _blockSize);
        }

        public bool TryResolveFile(string relativePath, out uint inodeNumber, out long fileSize, out List<(ulong PhysBlock, uint Count)> extents)
        {
            inodeNumber = 0;
            fileSize = 0;
            extents = [];

            uint cur = 2; // ext4 root inode
            foreach (var segment in relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                cur = FindChildInode(cur, segment);
                if (cur == 0) return false;
            }

            var inode = ReadInode(cur);
            var mode = Le16(inode, 0);
            if ((mode & 0xF000) != 0x8000) return false; // Regular file only

            var size = (long)(Le32(inode, 4) | ((ulong)Le32(inode, 0x6C) << 32));
            var exts = GetExtents(inode, 0x28);
            if (exts.Count == 0) return false;

            inodeNumber = cur;
            fileSize = size;
            extents = exts;
            return true;
        }

        public byte[] ReadFileBytes(long fileSize, List<(ulong PhysBlock, uint Count)> extents)
        {
            var buf = new byte[fileSize];
            long copied = 0;
            foreach (var (physBlk, cnt) in extents)
            {
                long toRead = Math.Min(fileSize - copied, (long)cnt * _blockSize);
                if (toRead <= 0) break;
                var chunk = _vhd.ReadVirtual(_partOffset + (long)physBlk * _blockSize, (int)toRead);
                Buffer.BlockCopy(chunk, 0, buf, (int)copied, (int)toRead);
                copied += toRead;
            }
            return buf;
        }

        public void WriteFileBytesInPlace(byte[] newBytes, List<(ulong PhysBlock, uint Count)> extents)
        {
            long written = 0;
            foreach (var (physBlk, cnt) in extents)
            {
                long toWrite = Math.Min(newBytes.Length - written, (long)cnt * _blockSize);
                if (toWrite <= 0) break;
                _vhd.WriteVirtualInPlace(_partOffset + (long)physBlk * _blockSize, newBytes, (int)written, (int)toWrite);
                written += toWrite;
            }

            if (written != newBytes.Length)
                throw new InvalidOperationException("Extent block capacity did not cover the entire Active.sav file.");
        }

        private byte[] ReadInode(uint ino)
        {
            uint grp = (ino - 1) / _inodesPerGroup;
            uint idx = (ino - 1) % _inodesPerGroup;
            var gd = _vhd.ReadVirtual(_gdtOffset + (long)grp * _descSize, _descSize);
            ulong itableBlk = Le32(gd, 8);
            if (_descSize >= 64) itableBlk |= ((ulong)Le32(gd, 0x28) << 32);
            return _vhd.ReadVirtual(_partOffset + (long)itableBlk * _blockSize + (long)idx * _inodeSize, _inodeSize);
        }

        private List<(ulong PhysBlock, uint Count)> GetExtents(byte[] node, int off)
        {
            var list = new List<(ulong, uint)>();
            if (Le16(node, off) != 0xF30A) return list;
            ushort entries = Le16(node, off + 2);
            ushort depth = Le16(node, off + 6);
            if (depth == 0)
            {
                for (int i = 0; i < entries; i++)
                {
                    int e = off + 12 + i * 12;
                    uint eeLen = Le16(node, e + 4);
                    if (eeLen > 32768) eeLen -= 32768;
                    ulong start = Le32(node, e + 8) | ((ulong)Le16(node, e + 6) << 32);
                    list.Add((start, eeLen));
                }
            }
            else
            {
                for (int i = 0; i < entries; i++)
                {
                    int e = off + 12 + i * 12;
                    ulong leafBlk = Le32(node, e + 4) | ((ulong)Le16(node, e + 8) << 32);
                    var blk = _vhd.ReadVirtual(_partOffset + (long)leafBlk * _blockSize, _blockSize);
                    list.AddRange(GetExtents(blk, 0));
                }
            }
            return list;
        }

        private uint FindChildInode(uint dirIno, string targetName)
        {
            var inode = ReadInode(dirIno);
            var size = (long)(Le32(inode, 4) | ((ulong)Le32(inode, 0x6C) << 32));
            var exts = GetExtents(inode, 0x28);
            var data = ReadFileBytes(size, exts);

            int pos = 0;
            while (pos + 8 <= data.Length)
            {
                uint ino = Le32(data, pos);
                ushort recLen = Le16(data, pos + 4);
                byte nameLen = data[pos + 6];
                if (recLen == 0) break;
                if (ino != 0 && nameLen > 0 && pos + 8 + nameLen <= data.Length)
                {
                    var name = Encoding.UTF8.GetString(data, pos + 8, nameLen);
                    if (name == targetName) return ino;
                }
                pos += recLen;
            }
            return 0;
        }

        private static long FindExt4PartitionOffset(VhdDisk vhd)
        {
            var sb0 = vhd.ReadVirtual(1024, 1024);
            if (Le16(sb0, 0x38) == 0xEF53) return 0;

            var mbr = vhd.ReadVirtual(0, 512);
            if (Le16(mbr, 510) == 0xAA55)
            {
                for (int i = 0; i < 4; i++)
                {
                    int p = 446 + i * 16;
                    uint startLba = Le32(mbr, p + 8);
                    uint secs = Le32(mbr, p + 12);
                    if (secs == 0) continue;
                    var sbTest = vhd.ReadVirtual((long)startLba * 512 + 1024, 1024);
                    if (Le16(sbTest, 0x38) == 0xEF53) return (long)startLba * 512;
                }
            }
            return -1;
        }
    }

    private static uint Be32(byte[] b, int o) => ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
    private static ulong Be64(byte[] b, int o) => ((ulong)Be32(b, o) << 32) | Be32(b, o + 4);
    private static ushort Le16(byte[] b, int o) => BitConverter.ToUInt16(b, o);
    private static uint Le32(byte[] b, int o) => BitConverter.ToUInt32(b, o);
}
