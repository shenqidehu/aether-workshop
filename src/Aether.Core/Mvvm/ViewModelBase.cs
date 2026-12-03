using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Aether.Core.Mvvm
{
    /// <summary>
    /// 最小 MVVM 基类。不引 Prism / CommunityToolkit。
    /// 放在 Core 而不是 Shell，是因为协议模块（可能带 UI）也要用，
    /// 而模块不能反向引用 Shell。
    /// </summary>
    public abstract class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string name = null)
        {
            try { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); } catch { }
        }

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }
    }
}
