using System.ComponentModel;
using System.Windows;

namespace OptimusMini.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private bool _closing;
    private bool _closeStarted;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Closing += OnClosing;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        if (_closeStarted) return;
        _closeStarted = true;
        IsEnabled = false;
        try { await _viewModel.ShutdownAsync(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Ошибка завершения"); }
        finally
        {
            _closing = true;
            // Shutdown can complete synchronously; do not re-enter Window.Close
            // until WPF has left the original Closing callback.
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }
}
