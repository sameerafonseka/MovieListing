using MovieListing.Core.Services;

namespace MovieListing.Infrastructure.Services;

/// <summary>Process-wide notification so every open circuit can refresh its library navigation.</summary>
public sealed class LibraryChangeNotifier : ILibraryChangeNotifier
{
    public event Action? Changed;

    public void Notify() => Changed?.Invoke();
}
