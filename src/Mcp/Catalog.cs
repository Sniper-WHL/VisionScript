using System;
using System.Collections.Generic;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace MouseStudio
{
    internal static class Catalog
    {
        private static readonly string[] Names = { "list_workspace", "read_script", "preview_image", "validate_script", "create_script" };
        internal static bool Known(string name) { return Array.IndexOf(Names, name) >= 0; }
        private static object Text(string desc) { return new { type = "string", minLength = 1, description = desc }; }
        private static object Number(int low, int high, string desc) { return new { type = "integer", minimum = low, maximum = high, description = desc }; }
        private static object Shape(Obj properties, params string[] required)
        {
            return new { type = "object", properties, required, additionalProperties = false };
        }
        private static object Action(string description, bool timeout)
        {
            return new { description, anyOf = new object[] {
                Number(1, MouseScript.MaxIcons, "跳到指定步骤，第一步为 1。"),
                new { type = "string", @enum = timeout ? new[] { "next", "end_round", "stop" } :
                    new[] { "next", "skip_next", "end_round", "stop" } }
            }};
        }
        private const string Ref = "图片素材中的文件名，或 read_script 返回的图片引用，不能使用路径或网址。";
        private static object Area(string description)
        {
            return new {description, anyOf=new object[] {
                new {type="string", @enum=new[]{"all"}},
                Shape(new Obj {
                    {"x",Number(-1000000,1000000,"区域左边界，全局为屏幕坐标，后台为窗口内容区内的坐标")},
                    {"y",Number(-1000000,1000000,"区域上边界")},
                    {"width",Number(1,1000000,"像素宽度，不小于模板")},
                    {"height",Number(1,1000000,"像素高度，不小于模板")}
                },"x","y","width","height")
            }};
        }
        private static object Step(bool patch)
        {
            var props = new Obj {
                {"type", new { type="string", @enum=new[]{"click","decision","key"}, description="识图点击、只判断不点击、按键。" }},
                {"image", Text("click 和 decision 必填。"+Ref)},
                {"region",Area("目标图识图区域。用 all 恢复全部范围。")},
                {"expectedRegion",Area("仅 verify=appears，单独设置验证图区域。")},
                {"similarity", Number(85,100,"相似度百分比，默认 95。")},
                {"x", Number(0,4095,"图内点击横坐标，左上角是 (0,0)，默认中心。")},
                {"y", Number(0,4095,"图内点击纵坐标，必须和 x 同时提供。")},
                {"beforeClickMs", Number(0,MouseScript.MaxDuration,"识别后等多久再点，默认 500 毫秒。")},
                {"missing", new {type="string",@enum=new[]{"wait","skip","timeout"},description="默认 wait 一直等，skip 检查一次，timeout 限时等。"}},
                {"searchTimeoutMs",Number(1,MouseScript.MaxDuration,"仅 timeout，默认 5000 毫秒。")},
                {"onTimeout",Action("找图超时去向，默认 next 跳过本步。",true)},
                {"verify",new {type="string",@enum=new[]{"none","gone","appears"},description="默认不验证，或验证原图消失、成功图出现。"}},
                {"expected",Text("仅 appears 必填。"+Ref)},
                {"expectedSimilarity",Number(85,100,"成功图相似度，默认 95。")},
                {"verifyTimeoutMs",Number(1,MouseScript.MaxDuration,"点击后验证时限，默认 2000 毫秒。")},
                {"retries",Number(0,StepFlow.MaxRetries,"验证超时后额外重试次数，默认 0。")},
                {"key",new {description="key 步骤必填，可用 Enter、Esc、Space、A、F1 等键名或 list_workspace 返回的键码。",anyOf=new object[]{Text("单个按键"),Number(1,255,"按键码")}}},
                {"holdMs",Number(0,MouseScript.MaxDuration,"按住时长，默认 60 毫秒。")},
                {"requiresMatch",new {type="boolean",description="为 true 时，仅上方最近一次识图点击成功才按键。"}},
                {"waitMs",Number(0,MouseScript.MaxDuration,"成功完成之后或判断后的等待毫秒数，默认 0。")},
                {"yes",Action("成功、判断找到或按键后的去向。next 继续，skip_next 跳过下一步，end_round 结束本轮，stop 结束脚本。",false)},
                {"no",Action("仅图片步骤。点击失败、直接跳过或判断未找到时的去向，默认 next。",false)}
            };
            return Shape(props, patch ? new string[0] : new[] { "type" });
        }

        private static object Plan(bool write)
        {
            var props = new Obj {
                {"steps",new {type="array",minItems=1,maxItems=MouseScript.MaxIcons,items=Step(false),description="按执行顺序给完整步骤。与 source、edits 二选一。"}},
                {"source",Text("要修改的原脚本文件名。仅和 edits 搭配。")},
                {"edits",new {type="array",minItems=1,maxItems=MouseScript.MaxIcons,description="按原编号修改若干步骤。每项只提交要变更的字段，不插入或删除步骤。",
                    items=Shape(new Obj{{"step", Number(1,MouseScript.MaxIcons,"原步骤编号")},{"set",Step(true)}},"step","set")}}
            };
            if (write) props["name"]=Text("新文件名，如 任务-v2.json。只可新建，不会覆盖。");
            return Shape(props, write ? new[]{"name"} : new string[0]);
        }

        private static object Tool(int index, string description, object schema)
        {
            return new {name=Names[index],description,inputSchema=schema,
                annotations=new {readOnlyHint=index!=4, destructiveHint=false, idempotentHint=index!=4,openWorldHint=false}};
        }
        public static object[] Tools()
        {
            return new[] {
                Tool(0,"列出可用的脚本和图片素材文件名。首次使用或需要按键表时调用。不会读取图片内容。",
                    Shape(new Obj{{"includeKeys",new {type="boolean",description="附带全部可用的键码和显示名。"}}})),
                Tool(1,"把已有脚本转为可编辑步骤，附可复用图片引用及尺寸，不返回图片像素。",Shape(new Obj{{"name",Text("脚本文件名")}},"name")),
                Tool(2,"仅在需要识别用户指定的素材时，向客户端返回单张缩略图和原图尺寸。不截屏。",Shape(new Obj{{"image",Text(Ref)}},"image")),
                Tool(3,"检查VisionScript 脚本计划，返回步骤预览和跳转提示，不写文件。可提供完整 steps 或 source + edits。",Plan(false)),
                Tool(4,"根据已校验的计划在脚本目录新建VisionScript JSON，不运行、不覆盖。提供新 name 和完整 steps 或 source + edits。",Plan(true))
            };
        }
    }
}
