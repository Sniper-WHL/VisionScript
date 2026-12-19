using System;
using System.IO;
using System.Runtime.Serialization;

namespace MouseStudio
{
    internal enum CheckKind { None, Disappears, Appears, Decision }

    [DataContract]
    internal sealed class StepFlow
    {
        // Positive numbers are one-based step destinations. Zero means continue.
        public const int Stop = -1, EndRound = -2, SkipNext = -3;
        public const int MaxRetries = 99;
        public const int DefaultSearchTimeoutMs = 5000;
        [DataMember(Name = "searchTimeoutMs", EmitDefaultValue = false)] public int SearchTimeoutMs;
        [DataMember(Name = "onSearchTimeout", EmitDefaultValue = false)] public int OnSearchTimeout;
        [DataMember(Name = "check", EmitDefaultValue = false)] public CheckKind Check;
        [DataMember(Name = "expected", EmitDefaultValue = false)] public IconRule Expected;
        [DataMember(Name = "timeoutMs", EmitDefaultValue = false)] public int TimeoutMs;
        [DataMember(Name = "retries", EmitDefaultValue = false)] public int Retries;
        [DataMember(Name = "yes", EmitDefaultValue = false)] public int Yes;
        [DataMember(Name = "no", EmitDefaultValue = false)] public int No;
        public bool IsDecision { get { return Check == CheckKind.Decision; } }
        public bool Verifies { get { return Check == CheckKind.Disappears || Check == CheckKind.Appears; } }
        public bool Empty { get { return Check == CheckKind.None && Yes == 0 && No == 0 && SearchTimeoutMs == 0 && OnSearchTimeout == 0; } }
        public string TimeoutAction { get { return OnSearchTimeout == 0 ? "跳过本步" : Destination(OnSearchTimeout); } }

        public StepFlow Copy() { return (StepFlow)MemberwiseClone(); }

        public static string Destination(int number)
        {
            switch (number)
            {
                case 0: return "下一步";
                case Stop: return "结束脚本";
                case EndRound: return "结束本轮";
                case SkipNext: return "跳过下一步";
                default: return "第 " + number + " 步";
            }
        }

        public void Validate(IconRule owner, int count, bool? waitsForImage = null)
        {
            if (Yes < SkipNext || No < SkipNext || Yes > count || No > count ||
                OnSearchTimeout < EndRound || OnSearchTimeout > count)
                throw new InvalidDataException("跳转的步骤不存在，请重新选择。");
            if (SearchTimeoutMs < 0 || SearchTimeoutMs > MouseScript.MaxDuration)
                throw new InvalidDataException("找图超时须为 1 至 86400000 毫秒。");
            if (SearchTimeoutMs == 0 && OnSearchTimeout != 0)
                throw new InvalidDataException("请先为图片选择限时等待。");
            if (SearchTimeoutMs > 0 && (owner.IsKey || IsDecision || !(waitsForImage ?? owner.WaitForIcon)))
                throw new InvalidDataException("只有等待图片出现的点击步骤可以设置找图超时。");
            if (!Enum.IsDefined(typeof(CheckKind), Check) || (owner.IsKey && (Check != CheckKind.None || No != 0)))
                throw new InvalidDataException("步骤的图片判断设置无效。");
            if (IsDecision && (owner.WaitForIcon || owner.BeforeClickMs != 0 || owner.OffsetX != 0 || owner.OffsetY != 0))
                throw new InvalidDataException("图片判断不能设置点击参数。");
            if (Verifies)
            {
                if (TimeoutMs < 1 || TimeoutMs > MouseScript.MaxDuration)
                    throw new InvalidDataException("验证超时须为 1 至 86400000 毫秒。");
                if (Retries < 0 || Retries > MaxRetries)
                    throw new InvalidDataException("重试次数须为 0 至 " + MaxRetries + " 次。");
            }
            else if (TimeoutMs != 0 || Retries != 0)
                throw new InvalidDataException("请先设置点击验证方式。");
            if ((Check == CheckKind.Appears) != (Expected != null))
                throw new InvalidDataException("请为点击验证选择一张成功图片。");
            if (Expected != null)
            {
                if (Expected.IsKey || Expected.Flow != null)
                    throw new InvalidDataException("成功图片不能包含其他操作。");
                Expected.Validate();
            }
        }
    }
}
