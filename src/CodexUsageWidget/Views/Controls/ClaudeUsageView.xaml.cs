using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using CodexUsageWidget.Localization;

namespace CodexUsageWidget.Views.Controls;

public partial class ClaudeUsageView : System.Windows.Controls.UserControl
{
    public ClaudeUsageView() => InitializeComponent();

    private async void CopyLoginInstructionButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(Strings.Get("Claude_LoginInstruction"));
        }
        catch (ExternalException)
        {
            return;
        }

        CopyLoginInstructionButton.SetCurrentValue(ContentControl.ContentProperty,
            Strings.Get("Claude_LoginInstructionCopied"));
        await Task.Delay(TimeSpan.FromSeconds(2));
        CopyLoginInstructionButton.GetBindingExpression(ContentControl.ContentProperty)?.UpdateTarget();
    }
}
