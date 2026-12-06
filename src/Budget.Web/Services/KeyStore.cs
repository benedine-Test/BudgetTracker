using System.Net;
using Microsoft.JSInterop;

namespace Budget.Web.Services;

/// <summary>
/// The secret key, remembered on this phone only (browser storage).
/// If storage is unavailable (private browsing), the key simply lasts until the app is closed.
/// </summary>
public class KeyStore(IJSRuntime js)
{
    public string? Key { get; private set; }
    public bool Loaded { get; private set; }
    public event Action? Changed;

    public async Task LoadAsync()
    {
        Key = await js.InvokeAsync<string?>("budget.getKey");
        Loaded = true;
        Changed?.Invoke();
    }

    public async Task SetAsync(string key)
    {
        Key = key;
        await js.InvokeVoidAsync("budget.setKey", key);
        Changed?.Invoke();
    }

    public async Task ClearAsync()
    {
        Key = null;
        await js.InvokeVoidAsync("budget.setKey", null);
        Changed?.Invoke();
    }
}

/// <summary>Adds the key to every request, and forgets it if the server rejects it.</summary>
public class ApiKeyHandler(KeyStore keys) : DelegatingHandler
{
    public const string Header = "X-Api-Key";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var usedSavedKey = false;
        if (!request.Headers.Contains(Header) && keys.Key is { Length: > 0 } key)
        {
            request.Headers.TryAddWithoutValidation(Header, key);
            usedSavedKey = true;
        }

        var response = await base.SendAsync(request, ct);
        if (usedSavedKey && response.StatusCode == HttpStatusCode.Unauthorized)
            await keys.ClearAsync();
        return response;
    }
}

/// <summary>One short message at the bottom of the screen.</summary>
public class Toast
{
    public string? Message { get; private set; }
    public bool IsError { get; private set; }
    /// <summary>A button beside the message (e.g. Undo), or null.</summary>
    public string? ActionLabel { get; private set; }
    private Func<Task>? _action;
    public event Action? Changed;
    private int _version;

    public void Show(string message, bool isError = false) => Set(message, isError, null, null, isError ? 6000 : 3500);

    /// <summary>A message with a button, kept up longer so there's time to tap it.</summary>
    public void Show(string message, string actionLabel, Func<Task> action) => Set(message, false, actionLabel, action, 7000);

    /// <summary>Runs the button's action once, and clears the message first so it can't be tapped twice.</summary>
    public async Task RunActionAsync()
    {
        var action = _action;
        if (action is null) return;
        Set(null, false, null, null, 0);
        await action();
    }

    private void Set(string? message, bool isError, string? actionLabel, Func<Task>? action, int ms)
    {
        Message = message;
        IsError = isError;
        ActionLabel = actionLabel;
        _action = action;
        var mine = ++_version;
        Changed?.Invoke();
        if (message is not null) _ = HideLater(mine, ms);
    }

    public void Error(string message) => Show(message, true);

    private async Task HideLater(int version, int ms)
    {
        await Task.Delay(ms);
        if (version != _version) return;
        Message = null;
        ActionLabel = null;
        _action = null;
        Changed?.Invoke();
    }
}
