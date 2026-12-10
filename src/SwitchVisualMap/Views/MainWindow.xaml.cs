using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SwitchVisualMap.Views;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        if (FindName("TerminalLogBox") is TextBox textBox)
        {
            textBox.TextChanged += (s, e) => textBox.ScrollToEnd();
        }

        DataContextChanged += MainWindow_DataContextChanged;
    }

    private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ViewModels.MainViewModel oldVm)
        {
            oldVm.PropertyChanged -= Vm_PropertyChanged;
        }
        if (e.NewValue is ViewModels.MainViewModel newVm)
        {
            newVm.PropertyChanged += Vm_PropertyChanged;
        }
    }

    private void Vm_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "CredentialInput" && sender is ViewModels.MainViewModel vm)
        {
            if (string.IsNullOrEmpty(vm.CredentialInput))
            {
                if (FindName("CredPasswordBox") is PasswordBox pb && !string.IsNullOrEmpty(pb.Password))
                {
                    pb.Password = "";
                }
            }
        }
    }

    private void CredPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainViewModel vm && sender is PasswordBox pb)
        {
            vm.CredentialInput = pb.Password;
        }
    }

    private void TerminalLogBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (DataContext is ViewModels.MainViewModel vm)
        {
            vm.SendTerminalInput(e.Text);
        }
        e.Handled = true;
    }

    private void TerminalLogBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is ViewModels.MainViewModel vm)
        {
            // Intercept special keys that PreviewTextInput doesn't capture
            if (e.Key == Key.Enter)
            {
                vm.SendTerminalInput("\r\n");
                e.Handled = true;
            }
            else if (e.Key == Key.Back)
            {
                vm.SendTerminalInput("\x08");
                e.Handled = true;
            }
            else if (e.Key == Key.Tab)
            {
                vm.SendTerminalInput("\t");
                e.Handled = true;
            }
            else if (e.Key == Key.Space)
            {
                vm.SendTerminalInput(" ");
                e.Handled = true;
            }
        }
    }
}
