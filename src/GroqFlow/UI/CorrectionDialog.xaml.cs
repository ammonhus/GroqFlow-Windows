using System.Windows;

namespace GroqFlow.App.UI;

public partial class CorrectionDialog : Window
{
    public string CorrectSpelling => CorrectBox.Text.Trim();
    public string HeardAs => HeardBox.Text.Trim();

    public CorrectionDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => CorrectBox.Focus();
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (CorrectSpelling.Length == 0)
        {
            CorrectBox.Focus();
            return;
        }
        DialogResult = true;
    }
}
