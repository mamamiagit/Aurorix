using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;

namespace Aurorix.AssetFormat;

/// <summary>
/// Reads and writes Aurora .asset files (BK/GC/GL/SS files under GameData/{TitleId}_{ContentId}).
/// Header layout: 2048-byte AssetHeader followed by a variable-length image data blob.
/// </summary>
public sealed class AssetFile
{
    private const uint Magic = 0x52584541; // 'RXEA'
    private const int HeaderSize = 2048;
    /// <summary>Maximum total encoded image-data size supported by the Aurora asset format (512 MiB).</summary>
    public const int MaxImageDataLength = 512 * 1024 * 1024;
    private const int PackEntryCount = 25;
    private const int PackArrayOffset = 0x14;

    private readonly AssetPackEntry?[] _entries = new AssetPackEntry?[PackEntryCount];
    private byte[] _imageData = Array.Empty<byte>();
    private byte[] _preservedHeader = new byte[HeaderSize];

    /// <summary>True if Load() found this file cut short or otherwise damaged (e.g. the drive
    /// was pulled mid-save) and had to drop one or more images that were not fully there.</summary>
    public bool HadDamage { get; private set; }

    private static int IndexForType(AssetType type)
    {
        if (!Enum.IsDefined(typeof(AssetType), type))
            throw new ArgumentOutOfRangeException(nameof(type), type, "Expected one valid asset slot.");

        return type switch
        {
        AssetType.Icon => 0,
        AssetType.Banner => 1,
        AssetType.Boxart => 2,
        AssetType.Slot => 3,
        AssetType.Background => 4,
        _ when type.IsScreenshot() => 5 + ScreenshotNumber(type),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
    }

    private static int ScreenshotNumber(AssetType type)
    {
        // Screenshot1 = bit 5 ... Screenshot20 = bit 24
        uint bit = (uint)type;
        int position = 0;
        while ((bit & 1) == 0) { bit >>= 1; position++; }
        return position - 5;
    }

    /// <summary>Creates a brand-new, empty asset file (no images in any slot yet).</summary>
    public static AssetFile CreateNew() => new();

    /// <summary>Loads an existing asset file, or returns a new empty one if it doesn't exist yet.</summary>
    public static AssetFile LoadOrCreate(string path) => LoadOrCreate(path, out _);

    /// <summary>
    /// Same, but a file whose header is unreadable (empty, cut short, not an asset file) is
    /// treated as empty instead of throwing - otherwise one damaged file could never be
    /// replaced from inside the app. wasDamaged reports whether that (or a partial loss) happened.
    /// Real read errors (drive gone, access denied) still throw - those must not be mistaken for damage.
    /// </summary>
    public static AssetFile LoadOrCreate(string path, out bool wasDamaged)
    {
        wasDamaged = false;
        if (!File.Exists(path)) return CreateNew();
        try
        {
            var file = Load(path);
            wasDamaged = file.HadDamage;
            return file;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            wasDamaged = true;
            return CreateNew();
        }
    }

    /// <summary>
    /// Loads an existing asset without silently treating corruption as an empty file.
    /// Use this when an operation must preserve unrelated artwork slots.
    /// </summary>
    public static AssetFile LoadOrCreatePreservingExisting(string path)
    {
        var file = LoadOrCreate(path, out bool wasDamaged);
        if (wasDamaged)
            throw new InvalidDataException(
                $"'{path}' is damaged. Refusing to replace it because unrelated artwork could be lost.");
        return file;
    }

    public static AssetFile Load(string path)
    {
        CleanupOrphanedTemporaryFiles(path);
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);

        uint magic = reader.ReadUInt32BE();
        if (magic != Magic)
            throw new InvalidDataException($"'{path}' is not a valid Aurora .asset file (bad magic).");

        uint version = reader.ReadUInt32BE();
        if (version != 1)
            throw new NotSupportedException(
                $"'{path}' uses Aurora asset version {version}, but this version of Aurorix supports version 1 only.");

        uint imageDataLength = reader.ReadUInt32BE();
        EnsureImageDataLength(imageDataLength);
        reader.ReadUInt32BE(); // assetTypesFlag - re-derived from entries, not trusted on read
        reader.ReadUInt32BE(); // screenshotCount - re-derived on write

        var file = new AssetFile();

        for (int i = 0; i < PackEntryCount; i++)
        {
            AssetType type = TypeForIndex(i);
            long entryOffset = PackArrayOffset + (long)i * AssetPackEntry.EntrySize;
            var entry = AssetPackEntry.Read(reader, type, entryOffset);
            // Keep empty entries too: upstream preserves their stored offsets and texture-header
            // residue when a file is parsed and written again.
            file._entries[i] = entry;
        }

        stream.Position = 0;
        file._preservedHeader = reader.ReadBytes(HeaderSize);
        if (file._preservedHeader.Length != HeaderSize)
            throw new EndOfStreamException("The Aurora asset header is shorter than 2048 bytes.");

        stream.Position = HeaderSize;
        // Read only what is really there: a file cut short (drive pulled mid-save) holds less
        // data than its header promises. Images saved before the cut are still complete;
        // any image that runs past the end is dropped instead of crashing later in GetImage().
        long available = Math.Max(0, stream.Length - HeaderSize);
        file._imageData = reader.ReadBytes((int)Math.Min(Math.Min((long)imageDataLength, available), int.MaxValue));
        if (file._imageData.Length < imageDataLength) file.HadDamage = true;

        for (int i = 0; i < PackEntryCount; i++)
        {
            var e = file._entries[i];
            if (e is not { HasImage: true }) continue;

            bool rangeIsInvalid = e.ImageDataLength == 0 ||
                (long)e.ImageDataIndex + e.ImageDataLength > file._imageData.Length;
            bool supportedTextureIsTruncated = e.Width > 0 && e.Height > 0 &&
                e.Format is TextureFormat.Bc3 or TextureFormat.Rgba8 &&
                !HasEnoughImageData(e);
            if (rangeIsInvalid || supportedTextureIsTruncated)
            {
                file._entries[i] = null;
                file.HadDamage = true;
            }
        }

        return file;
    }

    private static AssetType TypeForIndex(int index) => index switch
    {
        0 => AssetType.Icon,
        1 => AssetType.Banner,
        2 => AssetType.Boxart,
        3 => AssetType.Slot,
        4 => AssetType.Background,
        _ => (AssetType)(1u << (index - 5 + 5)), // Screenshot(index-4)
    };

    /// <summary>
    /// Packs screenshots into Screenshot1, Screenshot2, ... while preserving each image's
    /// encoded bytes and texture metadata. Non-screenshot slots are not changed.
    /// </summary>
    public void CompactScreenshots()
    {
        var screenshots = new List<AssetPackEntry>();
        for (int i = 5; i < PackEntryCount; i++)
        {
            if (_entries[i] is { HasImage: true } entry)
                screenshots.Add(entry);
        }

        for (int i = 5; i < PackEntryCount; i++)
        {
            if (i - 5 < screenshots.Count)
            {
                var source = screenshots[i - 5];
                _entries[i] = CopyEntryForSlot(source, TypeForIndex(i));
            }
            else
            {
                _entries[i] = null;
            }
        }
    }

    /// <summary>
    /// Moves a populated screenshot to another screenshot slot, shifting the intervening
    /// screenshots by one position. Empty source slots are ignored.
    /// </summary>
    public void MoveScreenshot(int fromNumber, int toNumber)
    {
        if (fromNumber is < 1 or > 20)
            throw new ArgumentOutOfRangeException(nameof(fromNumber));
        if (toNumber is < 1 or > 20)
            throw new ArgumentOutOfRangeException(nameof(toNumber));
        if (fromNumber == toNumber)
            return;

        int from = 4 + fromNumber;
        int to = 4 + toNumber;
        if (_entries[from] is not { HasImage: true })
            return;

        var screenshots = new AssetPackEntry?[20];
        for (int i = 0; i < screenshots.Length; i++)
            screenshots[i] = _entries[i + 5];

        var moving = screenshots[fromNumber - 1];
        if (fromNumber < toNumber)
        {
            for (int i = fromNumber - 1; i < toNumber - 1; i++)
                screenshots[i] = screenshots[i + 1];
        }
        else
        {
            for (int i = fromNumber - 1; i > toNumber - 1; i--)
                screenshots[i] = screenshots[i - 1];
        }
        screenshots[toNumber - 1] = moving;

        for (int i = 0; i < screenshots.Length; i++)
            _entries[i + 5] = screenshots[i] is { HasImage: true } entry
                ? CopyEntryForSlot(entry, TypeForIndex(i + 5))
                : null;
    }

    private static AssetPackEntry CopyEntryForSlot(AssetPackEntry source, AssetType targetType) => new()
    {
        Type = targetType,
        HasImage = source.HasImage,
        ImageDataIndex = source.ImageDataIndex,
        ImageDataLength = source.ImageDataLength,
        Endian = source.Endian,
        Format = source.Format,
        Width = source.Width,
        Height = source.Height,
        Pitch = source.Pitch,
        PreservedRawEntry = source.PreservedRawEntry is null ? null : (byte[])source.PreservedRawEntry.Clone(),
    };

    /// <summary>Returns true if this asset file contains image data for the given slot.</summary>
    public bool HasImage(AssetType type) => _entries[IndexForType(type)] is { HasImage: true };

    private static bool HasEnoughImageData(AssetPackEntry entry)
    {
        int strideTexels = StrideTexelsFor(entry);
        if (strideTexels < entry.Width) return false;

        long requiredLength = entry.Format == TextureFormat.Bc3
            ? (long)(strideTexels / 4) * ((entry.Height + 3L) / 4L) * 16
            : (long)strideTexels * entry.Height * 4;
        return entry.ImageDataLength >= requiredLength;
    }

    /// <summary>
    /// The row stride (in texels) implied by an entry's declared Pitch (pitch * 32) - always
    /// use the entry's own Pitch when one is known (i.e. when decoding a loaded file, including
    /// ones this tool never wrote) rather than recomputing a guess from Width; only fall back to
    /// computing one when there's no Pitch yet, i.e. for a brand-new AssetPackEntry this tool is
    /// about to fill in itself.
    /// </summary>
    private static int StrideTexelsFor(AssetPackEntry entry) =>
        (entry.Pitch != 0 ? (int)entry.Pitch : AssetPackEntry.ComputePitch(entry.Width)) * 32;

    /// <summary>Decodes and returns the image for the given slot, or null if that slot is empty.</summary>
    public Bitmap? GetImage(AssetType type)
    {
        var entry = _entries[IndexForType(type)];
        if (entry is null || !entry.HasImage)
            return null;

        if (entry.Width <= 0 || entry.Height <= 0)
            throw new InvalidDataException("The asset entry has an unsupported or invalid texture size.");

        if (entry.Format is not (TextureFormat.Bc3 or TextureFormat.Rgba8))
            throw new NotSupportedException($"Texture format 0x{(uint)entry.Format:X2} is not supported.");

        if (!Enum.IsDefined(typeof(TextureEndian), entry.Endian))
            throw new InvalidDataException($"Texture endian mode {(uint)entry.Endian} is invalid.");

        int strideTexels = StrideTexelsFor(entry);
        if (strideTexels < entry.Width)
            throw new InvalidDataException("The asset entry's row pitch is smaller than its texture width.");

        long requiredLength = entry.Format == TextureFormat.Bc3
            ? (long)(strideTexels / 4) * ((entry.Height + 3L) / 4L) * 16
            : (long)strideTexels * entry.Height * 4;
        if (entry.ImageDataLength < requiredLength)
            throw new InvalidDataException("The asset entry's image data is shorter than its texture header requires.");

        byte[] raw = _imageData.AsSpan((int)entry.ImageDataIndex, (int)entry.ImageDataLength).ToArray();
        byte[] undone = UndoEndianSwap(raw, entry.Endian);
        byte[] rgba = entry.Format == TextureFormat.Bc3
            ? Bc3Codec.Decode(undone, entry.Width, entry.Height, strideTexels)
            : UnpadRowsFromStride(undone, entry.Width, entry.Height, strideTexels);

        return Rgba8ToBitmap(rgba, entry.Width, entry.Height);
    }

    /// <summary>
    /// Replaces the image in the given slot with the supplied bitmap. Encodes as BC3 by default
    /// (matching how Aurora itself authors assets); pass useCompression: false to store as
    /// uncompressed RGBA8 instead (larger file, but skips lossy block compression). The bitmap
    /// is used at its existing dimensions - resize before calling if you need a specific size.
    /// </summary>
    public void ReplaceImage(AssetType type, Bitmap image, bool useCompression = true)
    {
        // The texture header stores width and height in 13 bits each, so 8192 is the most it can
        // describe. A bigger image would be saved with a wrong size and come back garbled.
        const int MaxTextureSize = 8192;
        if (image.Width > MaxTextureSize || image.Height > MaxTextureSize)
            throw new InvalidOperationException(
                $"This image is {image.Width}x{image.Height}, but Xbox 360 artwork can be at most " +
                $"{MaxTextureSize}x{MaxTextureSize} pixels. Shrink it first and try again.");

        byte[] rgba = BitmapToRgba8(image);
        int pitch = AssetPackEntry.ComputePitch(image.Width);
        int strideTexels = pitch * 32;

        byte[] encoded;
        TextureFormat format;
        TextureEndian endian;

        if (useCompression)
        {
            encoded = Bc3Codec.Encode(rgba, image.Width, image.Height, out _, out _, strideTexels);
            format = TextureFormat.Bc3;
            endian = TextureEndian.Endian8In16;
        }
        else
        {
            // Pad each row out to the declared pitch, same as the BC3 path - the GPU's row
            // stride requirement applies to RGBA8 textures too, not just compressed ones.
            encoded = PadRowsToStride(rgba, image.Width, image.Height, strideTexels);
            format = TextureFormat.Rgba8;
            endian = TextureEndian.None;
        }

        byte[] swapped = ApplyEndianSwap(encoded, endian);

        int index = IndexForType(type);
        var entry = new AssetPackEntry
        {
            Type = type,
            HasImage = true,
            Width = image.Width,
            Height = image.Height,
            Format = format,
            Endian = endian,
            Pitch = (uint)pitch,
        };

        // Rebuild the image data blob: drop the old slot's bytes (if any) and append the new ones.
        // Simplest correct approach for a single-slot-per-file layout like GC/BK files;
        // for multi-slot files (GL, SS) this still works but is O(n) per replace.
        var existing = _entries[index];
        bool existingAliasesOtherSlots = existing is { HasImage: true } &&
            HasOverlappingImageData(index, existing.ImageDataIndex, existing.ImageDataLength);
        long newImageDataLength = existing is { HasImage: true } && !existingAliasesOtherSlots
            ? (long)_imageData.Length - existing.ImageDataLength + swapped.Length
            : (long)_imageData.Length + swapped.Length;
        EnsureImageDataLength(newImageDataLength);
        var newBlob = new List<byte>((int)newImageDataLength);

        if (existingAliasesOtherSlots)
        {
            // Another slot references at least part of this same byte range. Keep the original
            // bytes in place for that slot and append the replacement instead of rewriting them.
            entry.ImageDataIndex = (uint)_imageData.Length;
            newBlob.AddRange(_imageData);
            newBlob.AddRange(swapped);
        }
        else if (existing is { HasImage: true })
        {
            newBlob.AddRange(_imageData.AsSpan(0, (int)existing.ImageDataIndex).ToArray());
            int tailStart = (int)(existing.ImageDataIndex + existing.ImageDataLength);
            var tail = _imageData.AsSpan(tailStart).ToArray();
            uint removedLength = existing.ImageDataLength;

            entry.ImageDataIndex = existing.ImageDataIndex;
            newBlob.AddRange(swapped);
            newBlob.AddRange(tail);

            // Shift ImageDataIndex for every other entry that pointed after the removed region.
            ShiftOtherEntries(index, existing.ImageDataIndex, removedLength, (uint)swapped.Length);
        }
        else
        {
            entry.ImageDataIndex = (uint)_imageData.Length;
            newBlob.AddRange(_imageData);
            newBlob.AddRange(swapped);
        }

        entry.ImageDataLength = (uint)swapped.Length;
        _entries[index] = entry;
        _imageData = newBlob.ToArray();
    }

    /// <summary>
    /// Appends multiple already-encoded images from another asset file in one allocation.
    /// This avoids repeatedly rebuilding the growing image-data blob when adding a screenshot set.
    /// </summary>
    public void CopyImagesFrom(
        AssetFile source,
        IReadOnlyList<(AssetType SourceType, AssetType TargetType)> mappings)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(mappings);
        if (mappings.Count == 0)
            return;

        var pending = new List<(int TargetIndex, AssetPackEntry Entry, int SourceOffset, int Length)>(mappings.Count);
        var targetIndices = new HashSet<int>();
        long addedLength = 0;

        foreach ((AssetType sourceType, AssetType targetType) in mappings)
        {
            int sourceIndex = IndexForType(sourceType);
            int targetIndex = IndexForType(targetType);
            if (!targetIndices.Add(targetIndex))
                throw new ArgumentException("The image-copy mapping contains a duplicate target slot.", nameof(mappings));

            var sourceEntry = source._entries[sourceIndex];
            if (sourceEntry is not { HasImage: true })
                throw new InvalidOperationException($"The source asset has no image in slot {sourceType}.");
            if (_entries[targetIndex] is { HasImage: true })
                throw new InvalidOperationException($"The target asset already contains an image in slot {targetType}.");

            long sourceEnd = (long)sourceEntry.ImageDataIndex + sourceEntry.ImageDataLength;
            if (sourceEntry.ImageDataLength == 0 || sourceEnd > source._imageData.Length)
                throw new InvalidDataException($"The source image data for slot {sourceType} is outside the source asset.");

            var copiedEntry = CopyEntryForSlot(sourceEntry, targetType);
            pending.Add((
                targetIndex,
                copiedEntry,
                checked((int)sourceEntry.ImageDataIndex),
                checked((int)sourceEntry.ImageDataLength)));
            addedLength += sourceEntry.ImageDataLength;
        }

        long combinedLength = (long)_imageData.Length + addedLength;
        EnsureImageDataLength(combinedLength);
        byte[] combined = new byte[checked((int)combinedLength)];
        Buffer.BlockCopy(_imageData, 0, combined, 0, _imageData.Length);

        int destinationOffset = _imageData.Length;
        foreach (var item in pending)
        {
            Buffer.BlockCopy(
                source._imageData,
                item.SourceOffset,
                combined,
                destinationOffset,
                item.Length);
            item.Entry.ImageDataIndex = (uint)destinationOffset;
            item.Entry.ImageDataLength = (uint)item.Length;
            _entries[item.TargetIndex] = item.Entry;
            destinationOffset += item.Length;
        }

        _imageData = combined;
    }

    /// <summary>
    /// Copies one already-encoded image slot from another asset file without decoding or
    /// recompressing it. Other slots in this file are preserved.
    /// </summary>
    public void CopyImageFrom(AssetFile source, AssetType type)
    {
        ArgumentNullException.ThrowIfNull(source);
        int index = IndexForType(type);
        var sourceEntry = source._entries[index];
        if (sourceEntry is not { HasImage: true })
            throw new InvalidOperationException($"The source asset has no image in slot {type}.");

        var existing = _entries[index];
        bool existingAliasesOtherSlots = existing is { HasImage: true } &&
            HasOverlappingImageData(index, existing.ImageDataIndex, existing.ImageDataLength);
        long newImageDataLength = existing is { HasImage: true } && !existingAliasesOtherSlots
            ? (long)_imageData.Length - existing.ImageDataLength + sourceEntry.ImageDataLength
            : (long)_imageData.Length + sourceEntry.ImageDataLength;
        EnsureImageDataLength(newImageDataLength);

        byte[] sourceBytes = source._imageData
            .AsSpan((int)sourceEntry.ImageDataIndex, (int)sourceEntry.ImageDataLength)
            .ToArray();
        var copiedEntry = CopyEntryForSlot(sourceEntry, type);
        var newBlob = new List<byte>((int)newImageDataLength);

        if (existingAliasesOtherSlots)
        {
            // Preserve any other slot that aliases this byte range.
            copiedEntry.ImageDataIndex = (uint)_imageData.Length;
            newBlob.AddRange(_imageData);
            newBlob.AddRange(sourceBytes);
        }
        else if (existing is { HasImage: true })
        {
            newBlob.AddRange(_imageData.AsSpan(0, (int)existing.ImageDataIndex).ToArray());
            int tailStart = (int)(existing.ImageDataIndex + existing.ImageDataLength);
            newBlob.AddRange(sourceBytes);
            newBlob.AddRange(_imageData.AsSpan(tailStart).ToArray());

            copiedEntry.ImageDataIndex = existing.ImageDataIndex;
            ShiftOtherEntries(index, existing.ImageDataIndex, existing.ImageDataLength, sourceEntry.ImageDataLength);
        }
        else
        {
            copiedEntry.ImageDataIndex = (uint)_imageData.Length;
            newBlob.AddRange(_imageData);
            newBlob.AddRange(sourceBytes);
        }

        copiedEntry.ImageDataLength = sourceEntry.ImageDataLength;
        _entries[index] = copiedEntry;
        _imageData = newBlob.ToArray();
    }

    private bool HasOverlappingImageData(int changedIndex, uint offset, uint length)
    {
        if (length == 0) return false;
        long end = (long)offset + length;
        for (int i = 0; i < PackEntryCount; i++)
        {
            if (i == changedIndex || _entries[i] is not { HasImage: true } other || other.ImageDataLength == 0)
                continue;

            long otherStart = other.ImageDataIndex;
            long otherEnd = otherStart + other.ImageDataLength;
            if (otherStart < end && offset < otherEnd)
                return true;
        }
        return false;
    }

    private void ShiftOtherEntries(int changedIndex, uint oldOffset, uint oldLength, uint newLength)
    {
        int delta = (int)newLength - (int)oldLength;
        if (delta == 0) return;

        for (int i = 0; i < PackEntryCount; i++)
        {
            if (i == changedIndex) continue;
            var other = _entries[i];
            if (other is { HasImage: true } && other.ImageDataIndex > oldOffset)
                other.ImageDataIndex = (uint)(other.ImageDataIndex + delta);
        }
    }

    /// <summary>
    /// Saves safely: everything is written to a temporary file next to the real one first, and
    /// only once that is completely written does it replace the real file. If the drive is
    /// pulled mid-save, the original file is left as it was instead of half-overwritten.
    /// </summary>
    /// <remarks>
    /// The first time an existing file is replaced, its bytes are kept as
    /// "{name}.original.bak". Later saves never overwrite that copy.
    /// </remarks>
    public void Save(string path) =>
        Save(path, WriteTo, (temporaryPath, destinationPath) =>
        {
            KeepOriginal(destinationPath);
            File.Move(temporaryPath, destinationPath, overwrite: true);
        });

    internal static void KeepOriginal(string path)
    {
        string backupPath = path + ".original.bak";
        if (!File.Exists(path) || File.Exists(backupPath))
            return;

        // Copy under a temporary name so an interrupted copy is never mistaken for a backup.
        string partialPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, partialPath);
            try
            {
                // The destination is intentionally no-overwrite: another writer may have
                // completed the first backup while this writer was copying. In that case,
                // the existing backup is the required result and this save can continue.
                File.Move(partialPath, backupPath);
            }
            catch (IOException) when (File.Exists(backupPath))
            {
                // A concurrent writer won the first-backup race. Never replace its backup.
            }
        }
        finally
        {
            File.Delete(partialPath);
        }
    }

    /// <summary>
    /// Writes through a temporary file and promotes it only after the write callback returns.
    /// The callback overloads are internal so tests can deterministically simulate interrupted
    /// writes and denied promotion without relying on filesystem timing or machine permissions.
    /// Save is synchronous and has no mid-write cancellation point. Callers should check
    /// cancellation before invoking it. Once started, it either promotes the complete file or
    /// leaves the existing destination unchanged.
    /// </summary>
    internal void Save(string path, Action<string> writeTemporaryFile) =>
        Save(path, writeTemporaryFile, (temporaryPath, destinationPath) =>
            File.Move(temporaryPath, destinationPath, overwrite: true));

    internal void Save(
        string path,
        Action<string> writeTemporaryFile,
        Action<string, string> promoteTemporaryFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(writeTemporaryFile);
        ArgumentNullException.ThrowIfNull(promoteTemporaryFile);

        string tempPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            writeTemporaryFile(tempPath);
            promoteTemporaryFile(tempPath, path);
        }
        catch
        {
            try { File.Delete(tempPath); } catch { /* best effort */ }
            throw;
        }
    }

    private static void CleanupOrphanedTemporaryFiles(string path)
    {
        string directory = Path.GetDirectoryName(path) ?? ".";
        if (!Directory.Exists(directory))
            return;

        string prefix = Path.GetFileName(path) + ".";
        try
        {
            foreach (string candidate in Directory.EnumerateFiles(directory, prefix + "*.tmp"))
            {
                string name = Path.GetFileName(candidate);
                if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
                    !name.EndsWith(".tmp", StringComparison.Ordinal))
                    continue;

                string token = name[prefix.Length..^4];
                if (!Guid.TryParseExact(token, "N", out _))
                    continue;

                // A writer closes the temporary file just before promoting it. Do not
                // delete a recently written file during that small hand-off window, or a concurrent
                // reader could remove the file before File.Move. Crash leftovers are still cleaned
                // on a later load once they are at least seven days old.
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(candidate) < TimeSpan.FromDays(7))
                    continue;

                try { File.Delete(candidate); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void WriteTo(string path)
    {
        EnsureImageDataLength(_imageData.Length);
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        uint assetTypesFlag = 0;
        uint screenshotCount = 0;
        foreach (var entry in _entries)
        {
            if (entry is not { HasImage: true }) continue;
            assetTypesFlag |= (uint)entry.Type;
            if (entry.Type.IsScreenshot()) screenshotCount++;
        }

        // Preserve unrecognized future asset flags rather than clearing bits this version
        // does not understand.
        const uint KnownAssetTypesMask = 0x01FFFFFF;
        uint originalFlags = BinaryPrimitives.ReadUInt32BigEndian(_preservedHeader.AsSpan(12, 4));
        assetTypesFlag |= originalFlags & ~KnownAssetTypesMask;

        byte[] headerBytes = (byte[])_preservedHeader.Clone();
        using (var headerStream = new MemoryStream(headerBytes, writable: true))
        using (var headerWriter = new BinaryWriter(headerStream))
        {
            headerWriter.WriteUInt32BE(Magic);
            headerWriter.WriteUInt32BE(1u); // version
            headerWriter.WriteUInt32BE((uint)_imageData.Length);
            headerWriter.WriteUInt32BE(assetTypesFlag);
            headerWriter.WriteUInt32BE(screenshotCount);

            for (int i = 0; i < PackEntryCount; i++)
            {
                long entryOffset = PackArrayOffset + (long)i * AssetPackEntry.EntrySize;
                var entry = _entries[i] ?? new AssetPackEntry { Type = TypeForIndex(i), HasImage = false };
                entry.Write(headerWriter, entryOffset);
            }
        }

        // The original 2048-byte header is the template. Only modeled fields and changed
        // entries are updated, leaving reserved bytes untouched.
        writer.Write(headerBytes);
        writer.Write(_imageData);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    private static void EnsureImageDataLength(long length)
    {
        if (length > MaxImageDataLength)
            throw new NotSupportedException(
                $"Asset image data is {length:N0} bytes, above the supported maximum of {MaxImageDataLength:N0} bytes.");
    }

    // --- endian swap helpers ---

    private static byte[] ApplyEndianSwap(byte[] data, TextureEndian endian) => endian switch
    {
        TextureEndian.Endian8In16 => SwapEvery(data, 2),
        TextureEndian.Endian8In32 => SwapEvery(data, 4, reverseFull: true),
        TextureEndian.Endian16In32 => SwapWords(data),
        _ => data,
    };

    private static byte[] UndoEndianSwap(byte[] data, TextureEndian endian) =>
        // all three swap modes documented here are self-inverse
        ApplyEndianSwap(data, endian);

    private static byte[] SwapEvery(byte[] data, int groupSize, bool reverseFull = false)
    {
        var result = (byte[])data.Clone();
        for (int i = 0; i + groupSize <= result.Length; i += groupSize)
        {
            if (groupSize == 2)
            {
                (result[i], result[i + 1]) = (result[i + 1], result[i]);
            }
            else if (reverseFull)
            {
                Array.Reverse(result, i, groupSize);
            }
        }
        return result;
    }

    private static byte[] SwapWords(byte[] data)
    {
        var result = (byte[])data.Clone();
        for (int i = 0; i + 4 <= result.Length; i += 4)
        {
            (result[i], result[i + 2]) = (result[i + 2], result[i]);
            (result[i + 1], result[i + 3]) = (result[i + 3], result[i + 1]);
        }
        return result;
    }

    // --- row-stride helpers for the uncompressed RGBA8 path (BC3 handles its own padding
    // internally via Bc3Codec's strideTexels parameter) ---

    /// <summary>Pads each row of RGBA8 pixel data from `width` texels out to `strideTexels`,
    /// replicating the last real pixel of the row into the padding columns.</summary>
    private static byte[] PadRowsToStride(byte[] rgba, int width, int height, int strideTexels)
    {
        if (strideTexels == width) return rgba;

        byte[] result = new byte[strideTexels * height * 4];
        for (int y = 0; y < height; y++)
        {
            Buffer.BlockCopy(rgba, y * width * 4, result, y * strideTexels * 4, width * 4);

            int lastPixelOffset = y * width * 4 + (width - 1) * 4;
            for (int x = width; x < strideTexels; x++)
                Buffer.BlockCopy(rgba, lastPixelOffset, result, y * strideTexels * 4 + x * 4, 4);
        }
        return result;
    }

    /// <summary>Reverses PadRowsToStride: crops each row back down from `strideTexels` to `width`.</summary>
    private static byte[] UnpadRowsFromStride(byte[] data, int width, int height, int strideTexels)
    {
        if (strideTexels == width) return data;

        byte[] result = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(data, y * strideTexels * 4, result, y * width * 4, width * 4);
        return result;
    }

    // --- image conversion helpers (plain System.Drawing, no external image library) ---

    /// <summary>Reads a Bitmap into a top-left-origin, row-major RGBA8 byte array.</summary>
    private static byte[] BitmapToRgba8(Bitmap bmp)
    {
        int width = bmp.Width, height = bmp.Height;
        byte[] result = new byte[width * height * 4];

        var rect = new Rectangle(0, 0, width, height);
        var bmpData = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            byte[] sourceRow = new byte[width * 4];
            for (int y = 0; y < height; y++)
            {
                IntPtr rowPtr = bmpData.Scan0 + y * bmpData.Stride;
                System.Runtime.InteropServices.Marshal.Copy(rowPtr, sourceRow, 0, sourceRow.Length);
                int destinationOffset = y * width * 4;

                for (int x = 0; x < width; x++)
                {
                    int sourceOffset = x * 4;
                    int targetOffset = destinationOffset + sourceOffset;
                    result[targetOffset + 0] = sourceRow[sourceOffset + 2];
                    result[targetOffset + 1] = sourceRow[sourceOffset + 1];
                    result[targetOffset + 2] = sourceRow[sourceOffset + 0];
                    result[targetOffset + 3] = sourceRow[sourceOffset + 3];
                }
            }
        }
        finally
        {
            bmp.UnlockBits(bmpData);
        }
        return result;
    }

    /// <summary>Builds a Bitmap from a top-left-origin, row-major RGBA8 byte array.</summary>
    private static Bitmap Rgba8ToBitmap(byte[] data, int width, int height)
    {
        var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, width, height);
        var bmpData = bmp.LockBits(rect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            byte[] destinationRow = new byte[width * 4];
            for (int y = 0; y < height; y++)
            {
                int sourceOffset = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int pixelOffset = x * 4;
                    destinationRow[pixelOffset + 0] = data[sourceOffset + pixelOffset + 2];
                    destinationRow[pixelOffset + 1] = data[sourceOffset + pixelOffset + 1];
                    destinationRow[pixelOffset + 2] = data[sourceOffset + pixelOffset + 0];
                    destinationRow[pixelOffset + 3] = data[sourceOffset + pixelOffset + 3];
                }

                IntPtr rowPtr = bmpData.Scan0 + y * bmpData.Stride;
                System.Runtime.InteropServices.Marshal.Copy(
                    destinationRow, 0, rowPtr, destinationRow.Length);
            }
        }
        finally
        {
            bmp.UnlockBits(bmpData);
        }
        return bmp;
    }
}
