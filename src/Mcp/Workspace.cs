using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace MouseStudio
{
    // One instance per call. References never resolve relative to the client's working directory.
    internal sealed partial class Workspace
    {
        private static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
        internal static readonly string Scripts = Path.Combine(Home, "脚本");
        internal static readonly string Pictures = Path.Combine(Home, "图片素材");
        private static readonly string[] Formats = { ".png", ".jpg", ".jpeg", ".bmp", ".ico" };
        private const FileAttributes Unsafe = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;
        private readonly Dictionary<string, MouseScript> scripts = new Dictionary<string, MouseScript>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IconRule> pictures = new Dictionary<string, IconRule>(StringComparer.OrdinalIgnoreCase);
        private long pixels;
        private long sourceBytes;
        private readonly List<string> warnings = new List<string>();

        public object Call(string name, Obj args, out object image)
        {
            image = null;
            switch (name)
            {
                case "list_workspace":
                    Fields(args, "includeKeys");
                    var files = new Obj {
                        {"scripts", ListFiles(Scripts)}, {"images", ListFiles(Pictures)},
                        {"hint","图片用文件名或 read_script 的引用。只读取指定的脚本或图片。可先 validate_script 再 create_script。"}
                    };
                    if (Flag(args, "includeKeys")) files["keys"] = KeyChoice.All.Select(k => new {code=k.Code,label=k.Label}).ToArray();
                    return files;
                case "preview_image":
                    Fields(args, "image");
                    string reference = Str(args, "image");
                    var source = Template(reference).Preview;
                    image = Thumbnail(source);
                    return Size(reference, source);
                case "read_script":
                    Fields(args, "name");
                    string file = Str(args, "name");
                    var script = Load(file);
                    var images = new List<object>();
                    var steps = Describe(script, file, images);
                    return new { name=file, steps, images, warnings };
                case "validate_script": case "create_script":
                    bool save = name == "create_script";
                    Fields(args, save ? "name steps source edits" : "steps source edits");
                    string target = save ? PathFor(Scripts, Str(args, "name"), true) : null;
                    if (save && (File.Exists(target) || Directory.Exists(target)))
                        throw new InvalidDataException("同名脚本已存在，请换一个新文件名。");
                    var plan = GetPlan(args);
                    var prepared = Compile(plan);
                    if(args.ContainsKey("source") && Player.CanDetectEntry(prepared))
                        prepared.DetectEntry=Load(Str(args,"source")).DetectEntry;
                    if (save)
                    {
                        Directory.CreateDirectory(Scripts);
                        CheckFolder(Scripts);
                        prepared.SaveNew(target);
                    }
                    else prepared.CheckSerializedSize();
                    return new { valid=true, saved=save, name=save ? Path.GetFileName(target) : null,
                        stepCount=plan.Length, steps=plan, warnings };
                default: throw new InvalidDataException("没有此工具。");
            }
        }

        private static void CheckFolder(string path)
        {
            if (Directory.Exists(path) && (File.GetAttributes(path) & Unsafe) != 0)
                throw new InvalidDataException("请使用普通的本地脚本和图片素材文件夹，不支持链接或隐藏目录。");
        }

        private static bool SafeName(string folder, string file)
        {
            if (String.IsNullOrWhiteSpace(file) || file.Trim() != file || file.IndexOfAny(Path.GetInvalidFileNameChars()) != -1 ||
                file[0] == '.' || file.EndsWith(".") || file.Length > 255 || Path.IsPathRooted(file) ||
                Regex.IsMatch(file.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])$",
                              RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
            string ext = Path.GetExtension(file).ToLowerInvariant();
            return folder == Scripts ? ext == ".json" : Array.IndexOf(Formats,ext) >= 0;
        }

        private static string PathFor(string folder, string file, bool create = false)
        {
            if (create && !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) file += ".json";
            if (!SafeName(folder, file)) throw new InvalidDataException(folder == Scripts ?
                "请使用脚本目录下的普通 JSON 文件名，不要带路径。" : "请使用图片素材文件夹中的 PNG、JPG、JPEG、BMP 或 ICO 文件名，或已有脚本的图片引用。");
            CheckFolder(folder);
            string path = Path.Combine(folder, file);
            if (path.Length >= 260) throw new InvalidDataException("文件路径过长，请缩短文件名或解压路径。");
            if (File.Exists(path))
            {
                if ((File.GetAttributes(path) & Unsafe) != 0)
                    throw new InvalidDataException("不支持链接、隐藏文件或系统文件。");
            }
            else if (!create) throw new InvalidDataException("找不到「" + file + "」，请先用 list_workspace 核对名称。");
            return path;
        }

        private static string[] ListFiles(string folder)
        {
            CheckFolder(folder);
            if (!Directory.Exists(folder)) return new string[0];
            return new DirectoryInfo(folder).EnumerateFiles().Where(f => (f.Attributes & Unsafe) == 0 && SafeName(folder,f.Name))
                .Select(f => f.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private MouseScript Load(string name)
        {
            MouseScript original;
            if (scripts.TryGetValue(name, out original)) return original;
            string path = PathFor(Scripts, name);
            sourceBytes += new FileInfo(path).Length;
            if (sourceBytes > 256L*1024*1024) throw new InvalidDataException("本次引用的源脚本合计超过 256 MB。请分批使用。");
            original = MouseScript.Load(path);
            if (original.SkippedLegacyEvents)
                warnings.Add("「" + name + "」的旧录制内容已忽略，仅使用识图与手动按键。");
            scripts.Add(name, original);
            return original;
        }

        private IconRule Template(string reference)
        {
            IconRule rule;
            if (pictures.TryGetValue(reference,out rule)) return rule;
            string[] parts = reference.Split(new[]{':'}, 3);
            if (parts.Length == 3 && (parts[0]=="script" || parts[0]=="expected"))
            {
                int step;
                var list = Load(parts[2]).Icons;
                if (!Int32.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step<1 || step>list.Count)
                    throw new InvalidDataException("图片引用的步骤不存在。");
                rule = list[step-1];
                if (parts[0]=="expected") rule = rule.Flow == null ? null : rule.Flow.Expected;
                if (rule == null || rule.IsKey) throw new InvalidDataException("引用的步骤没有这张图片，请用 read_script 核对引用。");
                rule = rule.WithFlow(null);
            }
            else
            {
                using (var stream = File.OpenRead(PathFor(Pictures, reference)))
                    rule = new IconRule(IconRule.ReadImage(stream),95);
            }
            pictures.Add(reference,rule);
            return rule;
        }

        private IconRule UseImage(string reference)
        {
            var rule = Template(reference);
            pixels += (long)rule.Preview.PixelWidth * rule.Preview.PixelHeight;
            if (pixels > IconRule.MaxTotalPixels) throw new InvalidDataException("本脚本使用的图片总像素超过 67108864。");
            return rule;
        }

        private static object Size(string reference, BitmapSource image)
        {
            return new { image=reference, width=image.PixelWidth, height=image.PixelHeight };
        }

        private static object Thumbnail(BitmapSource source)
        {
            double scale = 512.0/Math.Max(source.PixelWidth,source.PixelHeight);
            if (scale < 1) source = new TransformedBitmap(source,new ScaleTransform(scale,scale));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var output = new MemoryStream())
            {
                encoder.Save(output);
                return new {type="image", mimeType="image/png",data=Convert.ToBase64String(output.GetBuffer(),0,(int)output.Length)};
            }
        }
    }
}
