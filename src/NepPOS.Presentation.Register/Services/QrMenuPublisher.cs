using NepPOS.Application.Catalog;
using NepPOS.Application.Hardware;
using NepPOS.Application.Hospitality;
using NepPOS.Application.Modifiers;
using NepPOS.Application.Sync;

namespace NepPOS.Presentation.Register.Services;

/// <summary>
/// Sends this store's QR menu to Head Office (products, prices, modifier groups, tables) and keeps the QR address it
/// answers with. The Hospitality page publishes on Save; the QR till publishes again every 30 minutes so price and
/// product changes reach the phones.
/// </summary>
public sealed class QrMenuPublisher
{
    private readonly IProductCatalogService _catalog;
    private readonly IModifierService _modifiers;
    private readonly IHeadOfficeClient _client;
    private readonly IHeadOfficeConnectionStore _connections;
    private readonly IRegisterSettingsStore _settings;

    public QrMenuPublisher(IProductCatalogService catalog, IModifierService modifiers, IHeadOfficeClient client,
        IHeadOfficeConnectionStore connections, IRegisterSettingsStore settings)
    {
        _catalog = catalog;
        _modifiers = modifiers;
        _client = client;
        _connections = connections;
        _settings = settings;
    }

    /// <summary>
    /// Pauses QR ordering (the menu goes offline and phones say to order at the counter) or starts it again (the menu
    /// is published). Returns null when it worked, or what went wrong.
    /// </summary>
    public async Task<string?> SetPausedAsync(bool paused, CancellationToken cancellationToken = default)
    {
        var current = _settings.Load();
        _settings.Save(current with { Hospitality = current.Hospitality with { QrPaused = paused } });
        if (!paused)
            return await PublishAsync(cancellationToken);
        if (_connections.Load() is not { } connection)
            return "This till isn't connected to Head Office, so phones can still order until it is.";
        try
        {
            await _client.PauseMenuAsync(connection, cancellationToken);
            return null;
        }
        catch (HeadOfficeException ex)
        {
            return $"Head Office didn't pause it: {ex.Message}";
        }
    }

    /// <summary>Publishes the menu. Returns null when it worked, or what went wrong (for the person). Does nothing while paused.</summary>
    public async Task<string?> PublishAsync(CancellationToken cancellationToken = default)
    {
        var settings = _settings.Load();
        if (settings.Hospitality.QrPaused)
            return "QR ordering is paused (QR orders → ▶ Resume).";
        if (_connections.Load() is not { } connection)
            return "This till isn't connected to Head Office (Manage → Head Office), so the QR menu can't go online.";
        var menu = QrMenuBuilder.Build(settings.Store.BusinessName, settings.Hospitality,
            await _catalog.GetAllActiveAsync(), await _modifiers.AllAsync(cancellationToken));
        if (menu.Items.Count == 0)
            return "No products to show: check the QR menu departments, and that the products have a price.";
        try
        {
            var published = await _client.PublishMenuAsync(connection, menu, cancellationToken);
            var current = _settings.Load();
            _settings.Save(current with
            {
                Hospitality = current.Hospitality with { QrOrderUrl = published.OrderUrl, QrPublishedUtc = DateTime.UtcNow }
            });
            return null;
        }
        catch (HeadOfficeException ex)
        {
            return $"Head Office didn't take the menu: {ex.Message}";
        }
    }
}
