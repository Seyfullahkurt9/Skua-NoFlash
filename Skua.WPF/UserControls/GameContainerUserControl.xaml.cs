using System.Windows.Controls;

namespace Skua.WPF.UserControls;

/// <summary>
/// Hosts the game view. Headless port: no Flash ActiveX / WindowsFormsHost / skua.swf loading;
/// the content is <see cref="HeadlessCanvasView"/>, which owns login and the headless game tabs.
/// </summary>
public partial class GameContainerUserControl : UserControl
{
    public GameContainerUserControl()
    {
        InitializeComponent();
    }
}
