using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace MouseStudio
{
    internal sealed class MouseStep
    {
        public readonly string Action;
        public readonly int X, Y;
        public int Key, Scan;
        public bool Extended;
        internal bool IsKey { get { return Action == "keyDown" || Action == "keyUp"; } }
        internal int KeyId { get { return Scan == 0 ? 512 + Key : Scan + (Extended ? 256 : 0); } }

        public MouseStep(string action, int x = 0, int y = 0)
        {
            Action = action;
            X = x;
            Y = y;
        }

        internal MouseStep KeyRelease()
        {
            return new MouseStep("keyUp") { Key = Key, Scan = Scan, Extended = Extended };
        }
    }

    [DataContract]
    internal sealed class MouseScript
    {
        public const int MaxDuration = 24 * 60 * 60 * 1000;
        public const int MaxIcons = 256;
        private const long MaxBytes = 128L * 1024 * 1024;
        private const int CurrentVersion = 6;
        [DataMember(Name = "version", IsRequired = true)] private int version = CurrentVersion;
        [DataMember(Name="detectEntry", EmitDefaultValue=false)] public bool DetectEntry;
        [DataMember(Name = "iconClicks", IsRequired = false)] public List<IconRule> Icons = new List<IconRule>();
        [DataMember(Name = "iconClick", EmitDefaultValue = false)] private IconRule legacyIcon;
        [DataContract] private sealed class LegacyEvent { }
        [DataMember(Name = "events", EmitDefaultValue = false)] private LegacyEvent[] legacyEvents;
        public bool SkippedLegacyEvents { get; private set; }

        [OnDeserialized]
        private void ImportSteps(StreamingContext context)
        {
            if (version < 1 || version > CurrentVersion) throw new InvalidDataException("此脚本版本暂不受支持。");
            if (Icons == null) Icons = new List<IconRule>();
            if (legacyIcon != null)
            {
                if (Icons.Count > 0) throw new InvalidDataException("脚本中包含重复的识图设置。");
                Icons.Add(legacyIcon);
            }
            SkippedLegacyEvents = legacyEvents != null && legacyEvents.Length > 0;
            legacyEvents = null;
            legacyIcon = null;
            version = CurrentVersion;
            if (SkippedLegacyEvents && Icons.Count == 0)
                throw new InvalidDataException("这个旧脚本只有录制内容，没有识图或手动按键步骤。原文件未修改。");
        }

        public void Validate()
        {
            if (Icons == null || Icons.Count == 0) throw new InvalidDataException("脚本中没有可执行的步骤。");
            if (Icons.Count > MaxIcons) throw new InvalidDataException("每个脚本最多可设置 " + MaxIcons + " 个编排步骤。");
            bool hasImage = false;
            long pixels = 0;
            foreach (var rule in Icons)
            {
                if (rule == null) throw new InvalidDataException("脚本中存在无效步骤。");
                rule.Validate();
                if (rule.Flow != null)
                {
                    rule.Flow.Validate(rule, Icons.Count);
                    var expected = rule.Flow.Expected;
                    if (expected != null) pixels += (long)expected.Preview.PixelWidth * expected.Preview.PixelHeight;
                }
                if (rule.RequiresMatch && !hasImage) throw new InvalidDataException("条件按键前需要先添加识图点击。");
                if (rule.IsKey) continue;
                if (rule.IsClick) hasImage = true;
                pixels += rule.Preview.PixelWidth * rule.Preview.PixelHeight;
                if (pixels > IconRule.MaxTotalPixels) throw new InvalidDataException("脚本图片的总像素超过 67108864，请缩小选区。");
            }
        }

        private static DataContractJsonSerializer Serializer()
        {
            return new DataContractJsonSerializer(typeof(MouseScript), new DataContractJsonSerializerSettings {
                MaxItemsInObjectGraph = 300000 + MaxIcons * 32 + 10
            });
        }

        public static MouseScript Load(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length > MaxBytes) throw new InvalidDataException("脚本文件超过 128 MB。");
                var script = Serializer().ReadObject(stream) as MouseScript;
                if (script == null) throw new InvalidDataException("脚本为空。");
                script.Validate();
                return script;
            }
        }

        private void WriteScript(Stream stream)
        {
            Validate();
            // Older players must never silently search outside a restricted area.
            version = Icons.Exists(item => item.Region != null || (item.Flow != null && item.Flow.Expected != null &&
                item.Flow.Expected.Region != null)) ? 6 :
                Icons.Exists(item => item.Flow != null && item.Flow.SearchTimeoutMs > 0) ? 5 :
                Icons.Exists(item => item.Flow != null) ? 4 : 3;
            Serializer().WriteObject(stream, this);
            if (stream.Length > MaxBytes) throw new InvalidDataException("脚本超过 128 MB，请减少图片或缩小选区后再保存。");
        }

        internal void CheckSerializedSize()
        {
            using (var stream = new MemoryStream()) WriteScript(stream);
        }

        public void Save(string path) { SaveFile(path, true); }
        internal void SaveNew(string path) { SaveFile(path, false); }

        private void SaveFile(string path, bool allowReplace)
        {
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Guid.NewGuid().ToString("N") + ".tmp");
            bool ownTemp = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownTemp = true;
                    WriteScript(stream);
                }
                if (!allowReplace) Load(temp);
                if (allowReplace && File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                ownTemp = false;
            }
            finally { if (ownTemp) File.Delete(temp); }
        }
    }
}
