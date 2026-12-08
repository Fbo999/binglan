using System.Windows;
using System.Windows.Input;

namespace BingLan.App.Windows;

/// <summary>
/// Asks whether a reminder should start over after the user has taken three check-ins back in a
/// row. Drawn in the card's own dark glass instead of the stock Windows message box, which reads as
/// a system error rather than something the card itself is saying.
/// </summary>
public partial class FocusRestartPromptWindow : Window
{
    public FocusRestartPromptWindow(string reminderName, string heading, string message, string yesText, string noText,
        string acceptLabel, string declineLabel)
    {
        InitializeComponent();
        HeadingText.Text = heading;
        MessageText.Text = message;
        OptionYesText.Text = yesText;
        OptionNoText.Text = noText;
        AcceptButton.Content = acceptLabel;
        DeclineButton.Content = declineLabel;
        Title = reminderName;
        Loaded += (_, _) => AcceptButton.Focus();
    }

    /// <summary>True when the reminder should be put back to the start of its day.</summary>
    public bool Restart { get; private set; }

    /// <summary>Shows the prompt over <paramref name="owner"/> and reports the answer.</summary>
    public static bool Ask(Window owner, string reminderName, string heading, string message, string yesText, string noText,
        string acceptLabel, string declineLabel)
    {
        var prompt = new FocusRestartPromptWindow(reminderName, heading, message, yesText, noText, acceptLabel, declineLabel);
        // The card lives on the desktop layer, so a plain owned window would open behind whatever
        // is in front; the prompt is modal anyway and closes as soon as it is answered.
        if (owner.IsLoaded)
        {
            prompt.Owner = owner;
        }
        prompt.ShowDialog();
        return prompt.Restart;
    }

    private void Accept_Click(object sender, RoutedEventArgs e) => Answer(true);

    private void Decline_Click(object sender, RoutedEventArgs e) => Answer(false);

    private void Answer(bool restart)
    {
        Restart = restart;
        // Setting DialogResult closes the dialog; a second Close() would be redundant.
        DialogResult = restart;
    }

    private void Shell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            Answer(false);
            e.Handled = true;
        }
    }
}
