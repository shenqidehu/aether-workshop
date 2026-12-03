using System;
using System.Windows.Input;

namespace Aether.Shell.ViewModels
{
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

        public event EventHandler CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; }
            remove { CommandManager.RequerySuggested -= value; }
        }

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
            try { CommandManager.InvalidateRequerySuggested(); } catch { }
        }
    }
}
