using System.Windows;

namespace WavelogDesk;

public partial class WelcomeWindow : Window
{
    /// <summary>true — пользователь выбрал автономный режим.</summary>
    public bool Standalone { get; private set; }

    public WelcomeWindow()
    {
        InitializeComponent();
    }

    void BtnWavelog_Click(object sender, RoutedEventArgs e)
    {
        Standalone = false;
        DialogResult = true;
    }

    void BtnStandalone_Click(object sender, RoutedEventArgs e)
    {
        Standalone = true;
        DialogResult = true;
    }
}
