using System.Windows;

namespace DumbMoviePlayer;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var app = new Application { ThemeMode = ThemeMode.Dark };
        // A joke may crash, but it should say why.
        app.DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show(e.Exception.Message, PlayerWindow.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        var window = new PlayerWindow();
        window.Loaded += (_, _) => { foreach (var file in args.Take(2)) window.Open(file); }; // a movie, perhaps with its .srt
        app.Run(window);
    }
}
