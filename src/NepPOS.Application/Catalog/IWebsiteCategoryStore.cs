namespace NepPOS.Application.Catalog;

/// <summary>
/// The website's categories, as Head Office last sent them (<c>categories.changed</c>). Kept on this PC so the product
/// editor can offer them offline. Empty until the website has sent its list.
/// </summary>
public interface IWebsiteCategoryStore
{
    IReadOnlyList<string> Load();

    void Save(IReadOnlyList<string> names);
}
