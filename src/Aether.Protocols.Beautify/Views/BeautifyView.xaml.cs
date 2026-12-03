using System;
using System.Windows.Controls;
using Aether.Core.Protocols;

namespace Aether.Protocols.Beautify.Views
{
    /// <summary>
    /// 美化页视图。
    /// 由 ProtocolManager 通过 manifest 的 view 字段反射创建，
    /// 创建后立刻调用 Initialize 注入上下文。
    /// </summary>
    public partial class BeautifyView : UserControl, IProtocolView, IDisposable
    {
        private BeautifyViewModel _vm;

        public BeautifyView()
        {
            InitializeComponent();
        }

        public void Initialize(IContext ctx, IProtocol protocol)
        {
            if (_vm != null) return;

            var proto = protocol as BeautifyProtocol;
            if (proto == null || ctx == null) return;

            _vm = new BeautifyViewModel(ctx, proto);
            DataContext = _vm;
            _vm.Start();
        }

        /// <summary>宿主关闭窗口时调用，转给 ViewModel 取消后台预取。</summary>
        public void Dispose()
        {
            try { _vm?.Dispose(); } catch { }
            _vm = null;
        }
    }
}
