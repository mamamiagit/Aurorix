        for (int i = 0; i < PackEntryCount; i++)
        {
            var e = file._entries[i];
            if (e is not { HasImage: true }) continue;

            bool rangeIsInvalid = (long)e.ImageDataIndex + e.ImageDataLength > file._imageData.Length;
            bool supportedTextureIsTruncated = e.Width > 0 && e.Height > 0 &&
                e.Format is TextureFormat.Bc3 or TextureFormat.Rgba8 &&
                !HasEnoughImageData(e);
            if (rangeIsInvalid || supportedTextureIsTruncated)
            {
                file._entries[i] = null;
                file.HadDamage = true;
            }
        }