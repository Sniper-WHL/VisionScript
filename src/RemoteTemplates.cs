using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;

namespace MouseStudio
{
    // Per playback only. Never modify, serialize, or lower the similarity of a source rule.
    internal sealed class RemoteTemplates
    {
        private static readonly double[] Scales = {
            1, .75, 4.0/3, 2.0/3, 1.5, .8, 1.25, .5, 2, 5.0/6, .625, .9
        };
        private const long PixelBudget=3L*1024*1024;
        private readonly Dictionary<IconRule,IconRule[]> cache=new Dictionary<IconRule,IconRule[]>();
        private long pixels;
        private int preferred;

        internal static string Label(IconRule source,IconRule candidate)
        {
            return (100.0*candidate.Preview.PixelWidth/source.Preview.PixelWidth).ToString("0.#")+"%";
        }

        private IconRule Get(IconRule rule,int index)
        {
            if (index==0) return rule;
            IconRule[] variants;
            if (cache.TryGetValue(rule,out variants) && variants[index]!=null) return variants[index];
            IconRule resized;
            try { resized=rule.ForMatch(Scales[index]); }
            catch (InvalidDataException) { return null; } // Small or low-detail images can lose all useful contrast.
            long cost=(long)resized.Preview.PixelWidth*resized.Preview.PixelHeight;
            if (cost>PixelBudget) return resized;
            if (cost+pixels>PixelBudget || cache.Count>=64)
            {
                cache.Clear();
                pixels=0;
                variants=null;
            }
            if (variants==null) cache[rule]=variants=new IconRule[Scales.Length];
            pixels+=cost;
            return variants[index]=resized;
        }

        public Point? Find(IconRule source,int[] frame,Size size,Rectangle limits,CancellationToken token,
                           Func<IconRule,Point,bool> allowed,Func<bool> expired,out IconRule matched,out double score)
        {
            matched=null;
            score=0;
            Point? best=null;
            int previous=preferred, selected=0;
            var tried=new HashSet<long>();
            for (int n=0;n<Scales.Length;n++)
            {
                token.ThrowIfCancellationRequested();
                if (expired!=null && expired()) break;
                int i=n==0 ? previous : n==previous ? 0 : n;
                int w=IconRule.ScaleSide(source.Preview.PixelWidth,Scales[i]);
                int h=IconRule.ScaleSide(source.Preview.PixelHeight,Scales[i]);
                if (w>limits.Width || h>limits.Height || w>IconRule.MaxSide || h>IconRule.MaxSide ||
                    w<8 || h<8 || !tried.Add(((long)w<<32)+h)) continue;
                var candidate=Get(source,i);
                if (candidate==null) continue;
                if (matched==null) matched=candidate;
                double value;
                var found=candidate.Matcher.FindScored(frame,size.Width,size.Height,token,out value,
                    p=>allowed(candidate,p),limits:limits);
                if (!found.HasValue || value<=score) continue;
                best=found;
                matched=candidate;
                score=value;
                selected=i;
                // On a strong match the remaining scales only add latency before the
                // fresh-pixel check. The script's configured threshold is always enforced.
                if (value>=98.5) break;
            }
            if (best.HasValue) preferred=selected;
            return best;
        }
    }
}
