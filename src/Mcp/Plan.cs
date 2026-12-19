using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Obj = System.Collections.Generic.Dictionary<string, object>;

namespace MouseStudio
{
    internal sealed partial class Workspace
    {
        private static void Fields(Obj data, string allowed)
        {
            if (data == null) throw new InvalidDataException("应提供 JSON 对象。");
            string[] fields = allowed.Split(' ');
            foreach (string key in data.Keys)
                if (Array.IndexOf(fields,key)<0) throw new InvalidDataException("此处不支持字段「"+key+"」。");
        }
        private static string Str(Obj data, string key, string fallback=null)
        {
            object value;
            if (!data.TryGetValue(key,out value) && fallback!=null) return fallback;
            if (String.IsNullOrWhiteSpace(value as string)) throw new InvalidDataException(key+" 需要非空文本。");
            return (string)value;
        }
        private static bool Flag(Obj data, string key)
        {
            object value;
            if (!data.TryGetValue(key,out value)) return false;
            if (!(value is bool)) throw new InvalidDataException(key+" 应为 true 或 false。");
            return (bool)value;
        }
        private static int Num(Obj data, string key, int fallback, int min=0, int max=MouseScript.MaxDuration)
        {
            object value;
            if (!data.TryGetValue(key,out value) && fallback>=min && fallback<=max) return fallback;
            if (!(value is int) || (int)value<min || (int)value>max)
                throw new InvalidDataException(key+" 须为 "+min+" 至 "+max+" 的整数。");
            return (int)value;
        }
        private static Obj[] Items(Obj data, string key)
        {
            object value;
            var items = data.TryGetValue(key,out value) ? value as object[] : null;
            if (items==null || items.Length<1 || items.Length>MouseScript.MaxIcons || items.Any(x=>!(x is Obj)))
                throw new InvalidDataException(key+" 须为包含 1 至 256 个对象的数组。");
            return items.Cast<Obj>().ToArray();
        }

        private static object ActionName(int value)
        {
            switch(value)
            {
                case 0: return "next";
                case StepFlow.Stop: return "stop";
                case StepFlow.SkipNext: return "skip_next";
                case StepFlow.EndRound: return "end_round";
                default: return value;
            }
        }

        private static int Destination(Obj item, string key, int count)
        {
            object value;
            if (!item.TryGetValue(key,out value) || (value as string)=="next") return 0;
            if ((value as string)=="stop") return StepFlow.Stop;
            if ((value as string)=="end_round") return StepFlow.EndRound;
            if (key!="onTimeout" && (value as string)=="skip_next") return StepFlow.SkipNext;
            if (value is int && (int)value>=1 && (int)value<=count) return (int)value;
            throw new InvalidDataException(key+" 跳转无效，请使用已有步骤编号（1 至 "+count+"）或支持的动作。");
        }

        private static int KeyCode(Obj item)
        {
            object value;
            item.TryGetValue("key", out value);
            if (value is int && KeyChoice.Supported((int)value)) return (int)value;
            string label = (value as string ?? "").Trim().ToUpperInvariant();
            switch (label)
            {
                case "回车": case "ENTER": return 13;
                case "空格": case "SPACE": return 32;
                case "CTRL": case "CONTROL": return 17;
                case "SHIFT": return 16;
                case "ALT": return 18;
                case "BACKSPACE": case "退格": return 8;
                case "ESCAPE": return 27;
            }
            foreach (var k in KeyChoice.All)
                if (k.Label.ToUpperInvariant()==label || ((System.Windows.Forms.Keys)k.Code).ToString().ToUpperInvariant()==label) return k.Code;
            throw new InvalidDataException("请使用单个支持的按键名或键码。可调用 list_workspace 并设置 includeKeys=true 查看可用按键。F9 和 F12 保留。");
        }

        private static Obj[] Describe(MouseScript script, string name, List<object> images)
        {
            var result = new List<Obj>();
            foreach (var rule in script.Icons)
            {
                int number = result.Count+1;
                var flow = rule.Flow ?? new StepFlow();
                var item = new Obj {{"type",rule.IsKey?"key":rule.IsDecision?"decision":"click"},
                                    {"waitMs",rule.WaitMs},{"yes",ActionName(flow.Yes)}};
                result.Add(item);
                if (rule.IsKey)
                {
                    item["key"]=KeyChoice.All.Find(k=>k.Code==rule.KeyCode).Label;
                    item["holdMs"]=rule.HoldMs;
                    item["requiresMatch"]=rule.RequiresMatch;
                    continue;
                }
                string reference = "script:"+number+":"+name;
                item["image"]=reference;
                images.Add(Size(reference,rule.Preview));
                item["similarity"]=rule.Similarity;
                if (rule.Region!=null) item["region"]=DescribeArea(rule.Region);
                item["no"]=ActionName(flow.No);
                if (rule.IsDecision) continue;
                item["x"]=rule.Preview.PixelWidth/2+rule.OffsetX;
                item["y"]=rule.Preview.PixelHeight/2+rule.OffsetY;
                item["beforeClickMs"]=rule.BeforeClickMs;
                item["missing"]=flow.SearchTimeoutMs>0?"timeout":rule.WaitForIcon?"wait":"skip";
                if (flow.SearchTimeoutMs>0)
                {
                    item["searchTimeoutMs"]=flow.SearchTimeoutMs;
                    item["onTimeout"]=ActionName(flow.OnSearchTimeout);
                }
                item["verify"]=flow.Expected!=null?"appears":flow.Verifies?"gone":"none";
                if (flow.Verifies)
                {
                    item["verifyTimeoutMs"]=flow.TimeoutMs;
                    item["retries"]=flow.Retries;
                }
                if (flow.Expected!=null)
                {
                    reference = "expected:"+number+":"+name;
                    item["expected"]=reference;
                    item["expectedSimilarity"]=flow.Expected.Similarity;
                    if(flow.Expected.Region!=null) item["expectedRegion"]=DescribeArea(flow.Expected.Region);
                    images.Add(Size(reference,flow.Expected.Preview));
                }
            }
            return result.ToArray();
        }

        private Obj[] GetPlan(Obj args)
        {
            if (args.ContainsKey("steps"))
            {
                if (args.ContainsKey("source") || args.ContainsKey("edits"))
                    throw new InvalidDataException("请提供完整 steps 或 source 与 edits，不能同时使用。");
                return Items(args,"steps");
            }
            string source = Str(args,"source");
            Obj[] patches = Items(args,"edits");
            var plan = Describe(Load(source), source, new List<object>());
            var changed = new HashSet<int>();
            foreach (var edit in patches)
            {
                Fields(edit,"step set");
                int step = Num(edit,"step",0,1,plan.Length);
                if (!changed.Add(step)) throw new InvalidDataException("请合并同一步骤的修改。");
                object data;
                var patch = edit.TryGetValue("set",out data) ? data as Obj : null;
                if (patch==null || patch.Count==0) throw new InvalidDataException("set 中请列出要修改的字段。");
                var row = plan[step-1];
                if (patch.ContainsKey("type") && Str(patch,"type")!=Str(row,"type"))
                    throw new InvalidDataException("更换步骤类型、增删或排序请提交完整 steps。");
                if (patch.ContainsKey("missing") && Str(patch,"missing")!="timeout")
                {
                    row.Remove("searchTimeoutMs"); row.Remove("onTimeout");
                }
                if (patch.ContainsKey("verify"))
                {
                    string check=Str(patch,"verify");
                    if (check!="appears") { row.Remove("expected"); row.Remove("expectedSimilarity"); row.Remove("expectedRegion"); }
                    if (check=="none") { row.Remove("verifyTimeoutMs"); row.Remove("retries"); }
                }
                if (patch.ContainsKey("image") && Str(row,"image")!=Str(patch,"image"))
                {
                    row.Remove("x"); row.Remove("y");
                }
                foreach (var pair in patch) row[pair.Key]=pair.Value;
            }
            return plan;
        }

        private MouseScript Compile(Obj[] plan)
        {
            var script = new MouseScript();
            for (int i=0; i<plan.Length; ++i)
            {
                try
                {
                    var rule = BuildStep(plan[i],plan.Length);
                    var f = rule.Flow ?? new StepFlow();
                    if (rule.IsClick && rule.WaitForIcon && f.SearchTimeoutMs==0)
                        warnings.Add("第 "+(i+1)+" 步会一直等待图片出现。");
                    if (new[]{f.Yes,f.No,f.OnSearchTimeout}.Any(n=>n>0 && n<=i+1))
                        warnings.Add("第 "+(i+1)+" 步有向前或原地跳转，请检查是否存在退出条件。");
                    script.Icons.Add(rule);
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException("第 "+(i+1)+" 步，"+ex.Message,ex);
                }
            }
            script.Validate();
            return script;
        }

        private static object DescribeArea(SearchRegion area)
        {
            return new Obj { {"x",area.X},{"y",area.Y},{"width",area.Width},{"height",area.Height} };
        }
        private static SearchRegion ReadArea(Obj item,string key)
        {
            object value;
            if (!item.TryGetValue(key,out value) || (value as string)=="all") return null;
            var area=value as Obj;
            Fields(area,"x y width height");
            return new SearchRegion(Num(area,"x",int.MinValue,-1000000,1000000), Num(area,"y",int.MinValue,-1000000,1000000),
                Num(area,"width",0,1,1000000), Num(area,"height",0,1,1000000));
        }
        private IconRule BuildStep(Obj item, int count)
        {
            string type=Str(item,"type");
            int wait=Num(item,"waitMs",0);
            var flow=new StepFlow { Yes=Destination(item,"yes",count) };
            const string common="type waitMs yes";
            if (type=="key")
            {
                Fields(item,common+" key holdMs requiresMatch");
                return IconRule.KeyStroke(KeyCode(item),Num(item,"holdMs",60),wait,Flag(item,"requiresMatch")).WithFlow(flow);
            }
            if (type!="click" && type!="decision") throw new InvalidDataException("type 必须为 click、decision 或 key。");
            flow.No=Destination(item,"no",count);
            int similarity=Num(item,"similarity",95,85,100);
            var template=UseImage(Str(item,"image")).WithRegion(ReadArea(item,"region"));
            const string picture=common+" image similarity no region";
            if (type=="decision")
            {
                Fields(item,picture);
                flow.Check=CheckKind.Decision;
                return template.Configure(similarity,wait,0,0,false,0).WithFlow(flow);
            }
            string allowed=picture+" x y beforeClickMs missing verify";
            string missing=Str(item,"missing","wait");
            if (missing=="timeout")
            {
                allowed+=" searchTimeoutMs onTimeout";
                flow.SearchTimeoutMs=Num(item,"searchTimeoutMs",StepFlow.DefaultSearchTimeoutMs,1);
                flow.OnSearchTimeout=Destination(item,"onTimeout",count);
            }
            else if (missing!="wait" && missing!="skip") throw new InvalidDataException("missing 应为 wait、skip 或 timeout。");
            string verify=Str(item,"verify","none");
            if (verify=="appears" || verify=="gone")
            {
                allowed+=" retries verifyTimeoutMs";
                flow.Check=verify=="appears"?CheckKind.Appears:CheckKind.Disappears;
                flow.TimeoutMs=Num(item,"verifyTimeoutMs",2000,1);
                flow.Retries=Num(item,"retries",0,0,StepFlow.MaxRetries);
                if (verify=="appears")
                {
                    allowed+=" expected expectedSimilarity expectedRegion";
                    flow.Expected=UseImage(Str(item,"expected")).WithRegion(ReadArea(item,"expectedRegion"))
                        .Configure(Num(item,"expectedSimilarity",95,85,100),0,0,0,false,0);
                }
            }
            else if (verify!="none") throw new InvalidDataException("verify 应为 none、gone 或 appears。");
            Fields(item,allowed);
            int w=template.Preview.PixelWidth, h=template.Preview.PixelHeight;
            if (item.ContainsKey("x")!=item.ContainsKey("y")) throw new InvalidDataException("请同时指定图内 x 和 y，或都不填以点击中心。");
            int x=Num(item,"x",w/2,0,w-1), y=Num(item,"y",h/2,0,h-1);
            return template.Configure(similarity,wait,x-w/2,y-h/2,missing!="skip",
                Num(item,"beforeClickMs",IconRule.DefaultBeforeClickMs)).WithFlow(flow);
        }
    }
}
