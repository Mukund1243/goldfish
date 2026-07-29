using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ContextLayer.UI;

public partial class OverlayWindow : Window
{
    public OverlayWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => Hide();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
    }

    public void ShowCentered()
    {
        ResultsPanel.Children.Clear();
        StatusText.Text = string.Empty;
        QuestionBox.Clear();
        Show();
        Activate();
        QuestionBox.Focus();
    }

    async void QuestionBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var question = QuestionBox.Text.Trim();
        if (question.Length == 0) return;
        e.Handled = true;

        ResultsPanel.Children.Clear();
        StatusText.Text = "Thinking…";
        QuestionBox.IsEnabled = false;

        try
        {
            var result = await App.AskAsync(question);
            StatusText.Text = string.Empty;
            RenderAnswer(result);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Error: " + ex.Message;
        }
        finally
        {
            QuestionBox.IsEnabled = true;
            QuestionBox.Focus();
        }
    }

    void RenderAnswer(AnswerResult result)
    {
        var answerBox = new TextBox
        {
            Text = result.Answer,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = System.Windows.Media.Brushes.Transparent,
            Foreground = System.Windows.Media.Brushes.White,
            BorderThickness = new Thickness(0),
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 8)
        };
        ResultsPanel.Children.Add(answerBox);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };

        var copy = new Button { Content = "Copy" };
        copy.Click += (_, _) => { App.CopyAnswer(result.Answer, result.AssistId); StatusText.Text = "Copied."; };

        var insert = new Button { Content = "Insert" };
        insert.Click += (_, _) => App.InsertAnswer(result.Answer, result.AssistId);

        buttons.Children.Add(copy);
        buttons.Children.Add(insert);
        ResultsPanel.Children.Add(buttons);

        var expander = new Expander
        {
            Header = "Show exact prompt",
            Foreground = System.Windows.Media.Brushes.Gray,
            Margin = new Thickness(0, 8, 0, 0)
        };
        expander.Content = new TextBox
        {
            Text = result.Prompt,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = System.Windows.Media.Brushes.Transparent,
            Foreground = System.Windows.Media.Brushes.LightGray,
            BorderThickness = new Thickness(0),
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 11
        };
        ResultsPanel.Children.Add(expander);
    }
}
