using Avalonia.Controls;
using Avalonia.Threading;

namespace AvatarAssetLoader.Views;

public partial class EditorDialog : UserControl
{
    public EditorDialog()
    {
        InitializeComponent();
        // フォルダやファイルを選んで入力欄に変わったら、名前から直せるようにする
        Form.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && Form.IsEffectivelyVisible)
                Dispatcher.UIThread.Post(() => { if (TitleBox.Focus()) TitleBox.SelectAll(); }, DispatcherPriority.Input);
        };
    }
}
