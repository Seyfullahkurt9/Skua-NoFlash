using System.Windows.Controls;

namespace Skua.WPF.UserControls;

/// <summary>
/// Headless replacement for the Flash game canvas.
/// Milestone 1: static placeholder. Milestone 2: Login panel when disconnected.
/// Milestone 3: TabControl with "Party / Hub" (WebView2) and "Live Room" (native WPF tactical view).
/// </summary>
public partial class HeadlessCanvasView : UserControl
{
    public HeadlessCanvasView()
    {
        InitializeComponent();
    }

    /// <summary>Updates the placeholder status line (used by later milestones for bridge status).</summary>
    public void SetStatus(string text)
    {
        StatusText.Text = text;
    }
}
