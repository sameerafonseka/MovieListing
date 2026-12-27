using MovieListing.Desktop.Services;

namespace MovieListing.Desktop;

public partial class MainPage : ContentPage
{
    private readonly PosterRequestHandler _posterRequests;
    private readonly VideoRequestHandler _videoRequests;

    public MainPage(IServiceProvider services)
    {
        InitializeComponent();
        _posterRequests = new PosterRequestHandler(services);
        _videoRequests = new VideoRequestHandler(services);
        blazorWebView.WebResourceRequested += OnWebResourceRequested;
    }

    private void OnWebResourceRequested(object? sender, WebViewWebResourceRequestedEventArgs e)
    {
        _posterRequests.Handle(e);
        if (!e.Handled)
        {
            _videoRequests.Handle(e);
        }
    }
}
