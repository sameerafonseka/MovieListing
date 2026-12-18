using MovieListing.Desktop.Services;

namespace MovieListing.Desktop;

public partial class MainPage : ContentPage
{
    private readonly PosterRequestHandler _posterRequests;

    public MainPage(IServiceProvider services)
    {
        InitializeComponent();
        _posterRequests = new PosterRequestHandler(services);
        blazorWebView.WebResourceRequested += OnWebResourceRequested;
    }

    private void OnWebResourceRequested(object? sender, WebViewWebResourceRequestedEventArgs e) =>
        _posterRequests.Handle(e);
}
