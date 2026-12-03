using System;
using System.Windows.Input;

namespace Aether.Core.Mvvm
{
    /// <summary>
    /// 极简 ICommand 实现。
    ///
    /// 不挂 WPF 的 CommandManager（那是 WPF 专属，Core 不能引用），
    /// 需要刷新按钮可用状态时显式调用 RaiseCanExecuteChanged()。
    /// 这样协议模块也能直接复用，不依赖 PresentationFramework。
    /// </summary>
    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object> _exec;
        private readonly Func<object, bool> _canExec;

        public RelayCommand(Action<object> exec, Func<object, bool> canExec = null)
        {
            _exec = exec ?? throw new ArgumentNullException(nameof(exec));
            _canExec = canExec;
        }

        public RelayCommand(Action exec) : this(_ => exec()) { }

        public event EventHandler CanExecuteChanged;

        public bool CanExecute(object parameter)
        {
            try { return _canExec == null || _canExec(parameter); }
            catch { return false; }
        }

        public void Execute(object parameter)
        {
            try { _exec(parameter); }
            catch { }
        }

        public void RaiseCanExecuteChanged()
        {
            try { CanExecuteChanged?.Invoke(this, EventArgs.Empty); } catch { }
        }
    }

    /// <summary>带泛型参数的版本，省掉界面里的强制转换。</summary>
    public sealed class RelayCommand<T> : ICommand
    {
        private readonly Action<T> _exec;
        private readonly Func<T, bool> _canExec;

        public RelayCommand(Action<T> exec, Func<T, bool> canExec = null)
        {
            _exec = exec ?? throw new ArgumentNullException(nameof(exec));
            _canExec = canExec;
        }

        public event EventHandler CanExecuteChanged;

        public bool CanExecute(object parameter)
        {
            try
            {
                if (_canExec == null) return true;
                return _canExec(Convert(parameter));
            }
            catch { return false; }
        }

        public void Execute(object parameter)
        {
            try { _exec(Convert(parameter)); }
            catch { }
        }

        public void RaiseCanExecuteChanged()
        {
            try { CanExecuteChanged?.Invoke(this, EventArgs.Empty); } catch { }
        }

        private static T Convert(object p)
        {
            if (p == null) return default;
            if (p is T t) return t;
            try { return (T)System.Convert.ChangeType(p, typeof(T)); }
            catch { return default; }
        }
    }
}
