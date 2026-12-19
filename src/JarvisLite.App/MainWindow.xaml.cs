using System.Windows;
using System.Windows.Input;
using JarvisLite.App.ViewModels;

namespace JarvisLite.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void ManualInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel.SubmitManualCommand.CanExecute(null))
        {
            _viewModel.SubmitManualCommand.Execute(null);
            e.Handled = true;
        }
    }
}
