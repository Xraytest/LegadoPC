using System.Windows;
using System.Windows.Input;

namespace LegadoPC.App.Views;

public partial class TextInputDialog : Window
{
    public string Value => InputBox.Text.Trim();

    public TextInputDialog(string title, string prompt, string initial = "", string placeholder = "", bool multiline = false)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        PromptText.Text = prompt;
        InputBox.Text = initial;
        InputBox.Tag = placeholder;
        if (multiline)
        {
            InputBox.AcceptsReturn = true;
            InputBox.TextWrapping = TextWrapping.Wrap;
            InputBox.MinHeight = 120;
            InputBox.VerticalContentAlignment = VerticalAlignment.Top;
            InputBox.Style = (Style)FindResource("MultiLineInput");
            InputBox.Padding = new Thickness(10, 8, 10, 8);
        }
        Loaded += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && InputBox.AcceptsReturn == false)
        {
            DialogResult = true;
            Close();
        }
    }

    public static string? Prompt(Window? owner, string title, string prompt, string initial = "", string placeholder = "", bool multiline = false)
    {
        var dlg = new TextInputDialog(title, prompt, initial, placeholder, multiline);
        if (owner != null) dlg.Owner = owner;
        return dlg.ShowDialog() == true ? dlg.Value : null;
    }
}
