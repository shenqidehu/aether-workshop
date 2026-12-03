using System.Windows.Controls;
using Aether.Core.Protocols;

namespace Aether.Protocols.Optimize.Views
{
    /// <summary>
    /// 一键优化页。宿主（Shell）反射创建本控件后调用 Initialize 注入上下文。
    /// </summary>
    public partial class OptimizeView : UserControl, IProtocolView
    {
        private OptimizeViewModel _vm;

        public OptimizeView()
        {
            InitializeComponent();
        }

        public void Initialize(IContext ctx, IProtocol protocol)
        {
            if (protocol is OptimizeProtocol proto)
            {
                _vm = new OptimizeViewModel(ctx, proto);
                DataContext = _vm;
            }
        }
    }
}
