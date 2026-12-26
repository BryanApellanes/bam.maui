namespace Bam.Maui.Hosting;

/// <summary>Gives the page a new window opens on. An app's navigator implements it.</summary>
public interface IAppStartPage
{
    /// <summary>The page the app opens on, built fresh for each window.</summary>
    /// <returns>The page.</returns>
    Page StartPage();
}
