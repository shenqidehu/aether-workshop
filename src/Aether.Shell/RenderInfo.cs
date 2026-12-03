using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Aether.Core.Protocols;

namespace Aether.Shell
{
    /// <summary>
    /// 渲染能力探测 + 档位判定。
    /// 判定必须是四项与运算 —— 实测发现 Win7 关 Aero 后 Tier 仍报 2 但实际走 CPU。
    /// 见 docs/03-总体设计方案-v3.md §4.4 ① 和 §9.2。
    /// </summary>
    public sealed class RenderInfo : IRenderInfo
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmIsCompositionEnabled(out bool enabled);

        public int TierRaw { get; private set; }
        public int TierLevel { get; private set; }
        public bool DwmEnabled { get; private set; }
        public int MaxTextureSize { get; private set; }
        public string GpuName { get; private set; } = "(未知)";

        /// <summary>A=全效果 / B=降级 / C=纯色块 / D=超纹理上限</summary>
        public char QualityTier { get; private set; } = 'C';

        public string TierDescription { get; private set; } = string.Empty;

        public static RenderInfo Probe(Window window = null)
        {
            var r = new RenderInfo();

            try
            {
                r.TierRaw = (int)RenderCapability.Tier;
                r.TierLevel = r.TierRaw >> 16;
            }
            catch { r.TierLevel = 0; }

            try
            {
                bool enabled;
                r.DwmEnabled = DwmIsCompositionEnabled(out enabled) == 0 && enabled;
            }
            catch { r.DwmEnabled = false; }

            try
            {
                var size = RenderCapability.MaxHardwareTextureSize;
                r.MaxTextureSize = (int)Math.Max(size.Width, size.Height);
            }
            catch { r.MaxTextureSize = 0; }

            // 判定
            bool tierOk = r.TierLevel >= 1;
            bool textureOk = r.MaxTextureSize <= 0 || r.MaxTextureSize >= 2048;

            if (!tierOk)
            {
                r.QualityTier = 'C';
                r.TierDescription = "Tier 0 · 纯软件渲染";
            }
            else if (!r.DwmEnabled)
            {
                r.QualityTier = 'B';
                r.TierDescription = "Tier " + r.TierLevel + " · DWM 关闭（实际走 CPU）";
            }
            else if (!textureOk)
            {
                r.QualityTier = 'D';
                r.TierDescription = "Tier " + r.TierLevel + " · 纹理上限过低";
            }
            else
            {
                r.QualityTier = 'A';
                r.TierDescription = "Tier " + r.TierLevel + " · 硬件加速";
            }

            return r;
        }

        public bool UseAnimations => QualityTier == 'A' || QualityTier == 'B';
        public bool UseEffects   => QualityTier == 'A';
        public bool UsePlainUi   => QualityTier == 'C' || QualityTier == 'D';
    }
}
