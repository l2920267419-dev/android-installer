using System;
using System.Text;

namespace AndroidInstaller.Services
{
    public sealed class ManifestInfo
    {
        public string PackageName { get; set; }
        public string VersionName { get; set; }
        public int VersionCode { get; set; } = -1;
        public int MinSdk { get; set; } = -1;
        public int TargetSdk { get; set; } = -1;
        public string SplitName { get; set; }
        public string Label { get; set; }
        public bool HasApplication { get; set; }
    }

    /// <summary>
    /// Minimal reader for Android's compiled binary XML (AndroidManifest.xml).
    /// Extracts package, version, split name and sdk levels without external tools.
    /// </summary>
    public static class AxmlParser
    {
        private const ushort ChunkStringPool = 0x0001;
        private const ushort ChunkXml = 0x0003;
        private const ushort ChunkStartElement = 0x0102;

        public static ManifestInfo Parse(byte[] data)
        {
            var info = new ManifestInfo();
            if (data == null || data.Length < 16) return info;

            int pos = 8;
            ushort firstType = ReadU16(data, 0);
            if (firstType == ChunkXml)
            {
                ushort headerSize = ReadU16(data, 2);
                if (headerSize >= 8) pos = headerSize;
            }

            StringPool pool = null;
            int guard = 0;
            while (pos + 8 <= data.Length && guard++ < 5000)
            {
                ushort chunkType = ReadU16(data, pos);
                ushort headerSize = ReadU16(data, pos + 2);
                uint chunkSize = ReadU32(data, pos + 4);
                if (chunkSize < 8 || pos + (long)chunkSize > data.Length) break;

                if (chunkType == ChunkStringPool && pool == null)
                {
                    pool = StringPool.Parse(data, pos, headerSize);
                }
                else if (chunkType == ChunkStartElement && pool != null)
                {
                    ParseStartElement(data, pos, headerSize, pool, info);
                }

                pos += (int)chunkSize;
            }

            if (string.IsNullOrWhiteSpace(info.SplitName)) info.SplitName = null;
            if (string.IsNullOrWhiteSpace(info.PackageName)) info.PackageName = null;
            return info;
        }

        private static void ParseStartElement(byte[] data, int pos, ushort headerSize, StringPool pool, ManifestInfo info)
        {
            if (pos + 36 > data.Length) return;

            string element = pool.Get(ReadU32(data, pos + 20));
            if (element == null) return;

            int attrStart = (int)ReadU16(data, pos + 24);
            int attrSize = (int)ReadU16(data, pos + 26);
            int attrCount = (int)ReadU16(data, pos + 28);

            if (attrSize < 20) return;
            int attrsBase = pos + headerSize + attrStart;

            for (int i = 0; i < attrCount; i++)
            {
                int a = attrsBase + i * attrSize;
                if (a + 20 > data.Length) break;

                string attrName = pool.Get(ReadU32(data, a + 4));
                if (attrName == null) continue;

                int dataType = data[a + 15];
                uint dataValue = ReadU32(data, a + 16);
                uint rawIndex = ReadU32(data, a + 8);

                string stringValue = dataType == 0x03 ? pool.Get(dataValue) : null;
                if (stringValue == null && rawIndex != 0xFFFFFFFF) stringValue = pool.Get(rawIndex);
                int intValue = (dataType == 0x10 || dataType == 0x11) ? unchecked((int)dataValue) : -1;

                if (element == "manifest")
                {
                    switch (attrName)
                    {
                        case "package":
                            if (stringValue != null) info.PackageName = stringValue.Trim();
                            break;
                        case "versionCode":
                            if (intValue >= 0) info.VersionCode = intValue;
                            break;
                        case "versionName":
                            if (stringValue != null) info.VersionName = stringValue.Trim();
                            break;
                        case "split":
                            if (stringValue != null) info.SplitName = stringValue.Trim();
                            break;
                    }
                }
                else if (element == "uses-sdk")
                {
                    if (attrName == "minSdkVersion")
                    {
                        if (intValue >= 0) info.MinSdk = intValue;
                        else if (stringValue != null)
                        {
                            int.TryParse(stringValue, out var parsed);
                            info.MinSdk = parsed;
                        }
                    }
                    else if (attrName == "targetSdkVersion")
                    {
                        if (intValue >= 0) info.TargetSdk = intValue;
                    }
                }
                else if (element == "application")
                {
                    info.HasApplication = true;
                    if (attrName == "label" && dataType == 0x03 && stringValue != null)
                    {
                        info.Label = stringValue.Trim();
                    }
                }
            }
        }

        private static ushort ReadU16(byte[] d, int offset)
        {
            if (offset < 0 || offset + 2 > d.Length) return 0;
            return (ushort)(d[offset] | (d[offset + 1] << 8));
        }

        private static uint ReadU32(byte[] d, int offset)
        {
            if (offset < 0 || offset + 4 > d.Length) return 0;
            return (uint)(d[offset] | (d[offset + 1] << 8) | (d[offset + 2] << 16) | (d[offset + 3] << 24));
        }

        private static int ReadLength8(byte[] d, ref int p)
        {
            if (p >= d.Length) return 0;
            int value = d[p++];
            if ((value & 0x80) != 0)
            {
                if (p >= d.Length) return 0;
                value = ((value & 0x7F) << 8) | d[p++];
            }
            return value;
        }

        private static int ReadLength16(byte[] d, ref int p)
        {
            if (p + 2 > d.Length) return 0;
            int value = ReadU16(d, p);
            p += 2;
            if ((value & 0x8000) != 0)
            {
                if (p + 2 > d.Length) return value & 0x7FFF;
                value = (value & 0x7FFF) | (ReadU16(d, p) << 15);
                p += 2;
            }
            return value;
        }

        private sealed class StringPool
        {
            private string[] _strings = Array.Empty<string>();

            public string Get(uint index)
            {
                if (_strings == null || index >= (uint)_strings.Length) return null;
                return _strings[index];
            }

            public static StringPool Parse(byte[] data, int start, ushort headerSize)
            {
                var pool = new StringPool();
                if (start + 28 > data.Length) return pool;

                int count = (int)ReadU32(data, start + 8);
                int flags = (int)ReadU32(data, start + 16);
                uint stringsStart = ReadU32(data, start + 20);
                if (count <= 0 || count > 200000) return pool;

                var strings = new string[count];
                int offsetsBase = start + headerSize;
                int dataBase = start + (int)stringsStart;
                bool utf8 = (flags & 0x100) != 0;

                for (int i = 0; i < count; i++)
                {
                    int offsetPos = offsetsBase + i * 4;
                    if (offsetPos + 4 > data.Length) break;
                    int offset = (int)ReadU32(data, offsetPos);
                    int p = dataBase + offset;
                    if (p < 0 || p >= data.Length)
                    {
                        strings[i] = string.Empty;
                        continue;
                    }

                    try
                    {
                        if (utf8)
                        {
                            int charLength = ReadLength8(data, ref p);
                            int byteLength = ReadLength8(data, ref p);
                            if (byteLength <= 0) byteLength = charLength;
                            if (p + byteLength > data.Length) byteLength = Math.Max(0, data.Length - p);
                            strings[i] = Encoding.UTF8.GetString(data, p, byteLength);
                            p += byteLength;
                            if (p < data.Length && data[p] == 0) p++;
                        }
                        else
                        {
                            int charLength = ReadLength16(data, ref p);
                            if (p + charLength * 2 > data.Length)
                            {
                                charLength = Math.Max(0, (data.Length - p) / 2);
                            }
                            strings[i] = Encoding.Unicode.GetString(data, p, charLength * 2);
                            p += charLength * 2;
                        }
                    }
                    catch
                    {
                        strings[i] = string.Empty;
                    }
                }

                pool._strings = strings;
                return pool;
            }
        }
    }
}
