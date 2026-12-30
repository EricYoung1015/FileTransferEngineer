using Microsoft.Maui.Controls.Shapes;

namespace FileManager.Maui.Views;

public partial class PreviewPage
{
    private ScrollView? _textView;
    private Label? _textLabel;
    private ImagePreviewView? _imageView;
    private PdfPreviewView? _pdfView;
    private SafePreviewWebView? _documentView;
    private Grid? _archiveView;
    private Button? _archiveUpButton;
    private Label? _archivePathLabel;
    private Label? _archiveCountLabel;
    private CollectionView? _archiveList;
    private ScrollView? _messageView;
    private Label? _messageGlyphLabel;
    private Label? _messageTitleLabel;
    private Label? _messageBodyLabel;
    private Label? _suggestionLabel;
    private Button? _primaryMessageButton;

    private ScrollView TextView => _textView ??= CreateTextView();
    private Label TextLabel => _textLabel!;
    private ImagePreviewView ImageView
    {
        get
        {
            if (_imageView is null)
            {
                _imageView = new ImagePreviewView();
                SetContent(_imageView);
            }

            return _imageView;
        }
    }

    private PdfPreviewView PdfView
    {
        get
        {
            if (_pdfView is null)
            {
                _pdfView = new PdfPreviewView();
                SetContent(_pdfView);
            }

            return _pdfView;
        }
    }

    private SafePreviewWebView DocumentView
    {
        get
        {
            if (_documentView is null)
            {
                _documentView = new SafePreviewWebView();
                SetContent(_documentView);
            }

            return _documentView;
        }
    }
    private Grid ArchiveView => _archiveView ??= CreateArchiveView();
    private Button ArchiveUpButton => _archiveUpButton!;
    private Label ArchivePathLabel => _archivePathLabel!;
    private Label ArchiveCountLabel => _archiveCountLabel!;
    private CollectionView ArchiveList => _archiveList!;
    private ScrollView MessageView => _messageView ??= CreateMessageView();
    private Label MessageGlyphLabel => _messageGlyphLabel!;
    private Label MessageTitleLabel => _messageTitleLabel!;
    private Label MessageBodyLabel => _messageBodyLabel!;
    private Label SuggestionLabel => _suggestionLabel!;
    private Button PrimaryMessageButton => _primaryMessageButton!;

    private ScrollView CreateTextView()
    {
        _textLabel = new Label
        {
            Margin = new Thickness(18, 10, 18, 28),
            FontFamily = "monospace",
            FontSize = 14,
            LineHeight = 1.35,
            TextColor = ThemeColor("#20242a", "#e8ebef")
        };
        var view = new ScrollView { Content = _textLabel, IsVisible = false };
        _textView = view;
        SetContent(view);
        return view;
    }

    private Grid CreateArchiveView()
    {
        _archiveUpButton = new Button
        {
            Text = "上一级",
            Padding = new Thickness(11, 6),
            CornerRadius = 9
        };
        _archiveUpButton.Clicked += OnArchiveUpClicked;
        _archivePathLabel = new Label
        {
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.MiddleTruncation,
            FontSize = 13,
            TextColor = ThemeColor("#3f4650", "#d5d9e0")
        };
        _archiveCountLabel = new Label
        {
            VerticalOptions = LayoutOptions.Center,
            FontSize = 12,
            TextColor = ThemeColor("#707884", "#9ca4af")
        };
        var header = new Grid
        {
            Padding = new Thickness(12, 8),
            ColumnSpacing = 8,
            BackgroundColor = ThemeColor("#eef1f5", "#20252e"),
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        header.Add(_archiveUpButton);
        header.Add(_archivePathLabel, 1);
        header.Add(_archiveCountLabel, 2);

        _archiveList = new CollectionView
        {
            SelectionMode = SelectionMode.Single,
            ItemsSource = _archiveRows,
            ItemTemplate = new DataTemplate(CreateArchiveRow)
        };
        _archiveList.SelectionChanged += OnArchiveSelectionChanged;
        var view = new Grid
        {
            IsVisible = false,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            }
        };
        view.Add(header);
        view.Add(_archiveList, 0, 1);
        _archiveView = view;
        SetContent(view);
        return view;
    }

    private static View CreateArchiveRow()
    {
        var glyph = new Label { FontSize = 19, VerticalOptions = LayoutOptions.Center };
        glyph.SetBinding(Label.TextProperty, nameof(ArchiveRow.Glyph));
        var name = new Label
        {
            FontSize = 14,
            LineBreakMode = LineBreakMode.TailTruncation,
            TextColor = ThemeColor("#20242a", "#eef1f5")
        };
        name.SetBinding(Label.TextProperty, nameof(ArchiveRow.Name));
        var detail = new Label
        {
            FontSize = 11,
            LineBreakMode = LineBreakMode.TailTruncation,
            TextColor = ThemeColor("#707884", "#9ca4af")
        };
        detail.SetBinding(Label.TextProperty, nameof(ArchiveRow.Detail));
        var text = new VerticalStackLayout
        {
            VerticalOptions = LayoutOptions.Center,
            Spacing = 1,
            Children = { name, detail }
        };
        var chevron = new Label
        {
            Text = "›",
            FontSize = 22,
            VerticalOptions = LayoutOptions.Center,
            TextColor = Color.FromArgb("#929aa5")
        };
        var row = new Grid
        {
            Padding = new Thickness(15, 11),
            ColumnSpacing = 8,
            BackgroundColor = ThemeColor("#ffffff", "#1b1f25"),
            ColumnDefinitions =
            {
                new ColumnDefinition(34),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        row.Add(glyph);
        row.Add(text, 1);
        row.Add(chevron, 2);
        return row;
    }

    private ScrollView CreateMessageView()
    {
        _messageGlyphLabel = new Label
        {
            Text = "▧",
            FontSize = 58,
            HorizontalTextAlignment = TextAlignment.Center,
            TextColor = ThemeColor("#7a8798", "#aab5c4")
        };
        _messageTitleLabel = new Label
        {
            FontSize = 22,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
            TextColor = ThemeColor("#20242a", "#f1f3f6")
        };
        _messageBodyLabel = new Label
        {
            FontSize = 14,
            LineHeight = 1.35,
            HorizontalTextAlignment = TextAlignment.Center,
            TextColor = ThemeColor("#626b78", "#b1b9c5")
        };
        _suggestionLabel = new Label
        {
            FontSize = 13,
            HorizontalTextAlignment = TextAlignment.Center,
            TextColor = ThemeColor("#254b83", "#c5d8ff")
        };
        var suggestion = new Border
        {
            Padding = new Thickness(13, 10),
            BackgroundColor = ThemeColor("#edf2fc", "#25334a"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 11 },
            Content = _suggestionLabel
        };
        _primaryMessageButton = new Button
        {
            Text = "用其他应用打开",
            HeightRequest = 46,
            CornerRadius = 12
        };
        _primaryMessageButton.Clicked += OnPrimaryMessageClicked;
        var stack = new VerticalStackLayout
        {
            Padding = new Thickness(32, 54),
            MaximumWidthRequest = 520,
            HorizontalOptions = LayoutOptions.Center,
            Spacing = 13,
            Children =
            {
                _messageGlyphLabel,
                _messageTitleLabel,
                _messageBodyLabel,
                suggestion,
                _primaryMessageButton
            }
        };
        var view = new ScrollView { Content = stack, IsVisible = false };
        _messageView = view;
        SetContent(view);
        return view;
    }

    private void SetContent(View view)
    {
        ContentSlot.Content = view;
        view.IsVisible = true;
    }

    private static Color ThemeColor(string light, string dark) =>
        Color.FromArgb(
            Application.Current?.RequestedTheme == AppTheme.Dark ? dark : light);
}
