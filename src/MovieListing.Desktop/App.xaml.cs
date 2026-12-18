namespace MovieListing.Desktop;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        InitializeComponent();
        _services = services;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(new MainPage(_services))
        {
            Title = "MovieListing",
            Width = 1200,
            Height = 760,
            MinimumWidth = 900,
            MinimumHeight = 600
        };
    }
}
