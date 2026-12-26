using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;

namespace AutoTreasureHunter.Services;

public sealed class NotificationService : IDisposable
{
    private const uint MbIconExclamation = 0x00000030;
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(10);

    private readonly Configuration _configuration;
    private readonly IPluginLog _log;
    private readonly HttpClient _httpClient;

    public NotificationService(Configuration configuration)
        : this(configuration, Svc.Log)
    {
    }

    public NotificationService(Configuration configuration, IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(log);

        _configuration = configuration;
        _log = log;
        _httpClient = new HttpClient
        {
            Timeout = HttpTimeout,
        };
        var asmVer = typeof(Plugin).Assembly.GetName().Version;
        var verStr = asmVer != null ? $"{asmVer.Major}.{asmVer.Minor}.{asmVer.Build}" : "0.1.0";
        _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AutoTreasureHunter", verStr));
    }

    public async Task SendAlertAsync(string title, string message, bool beep = true)
    {
        var safeTitle = string.IsNullOrWhiteSpace(title) ? Plugin.PluginName : title.Trim();
        var safeMessage = string.IsNullOrWhiteSpace(message) ? "(无详细内容)" : message.Trim();
        var formatted = $"[{Plugin.PluginName}] {safeTitle}\n{safeMessage}";

        if (beep && _configuration.EnableSystemBeep)
        {
            PlaySystemBeepNonBlocking();
        }

        var tasks = new List<Task>(2);

        if (_configuration.EnableTelegramPush &&
            !string.IsNullOrWhiteSpace(_configuration.TelegramBotToken) &&
            !string.IsNullOrWhiteSpace(_configuration.TelegramChatId))
        {
            tasks.Add(SendTelegramInternalAsync(
                _configuration.TelegramBotToken.Trim(),
                _configuration.TelegramChatId.Trim(),
                formatted));
        }

        if (_configuration.EnableDiscordPush &&
            !string.IsNullOrWhiteSpace(_configuration.DiscordWebhookUrl))
        {
            tasks.Add(SendDiscordInternalAsync(
                _configuration.DiscordWebhookUrl.Trim(),
                formatted));
        }

        if (tasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Warning(ex, "One or more alert push channels failed.");
            }
        }
    }

    public void TestBeep()
    {
        PlaySystemBeepNonBlocking();
    }

    public async Task<bool> TestTelegramAsync()
    {
        var token = _configuration.TelegramBotToken.Trim();
        var chatId = _configuration.TelegramChatId.Trim();

        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chatId))
        {
            _log.Warning("Telegram Bot Token or Chat ID is empty.");
            return false;
        }

        return await SendTelegramInternalAsync(
            token,
            chatId,
            $"[{Plugin.PluginName}] Telegram 推送测试成功 ({DateTime.Now:yyyy-MM-dd HH:mm:ss})").ConfigureAwait(false);
    }

    public async Task<bool> TestDiscordAsync()
    {
        var webhookUrl = _configuration.DiscordWebhookUrl.Trim();
        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            _log.Warning("Discord Webhook URL is empty.");
            return false;
        }

        return await SendDiscordInternalAsync(
            webhookUrl,
            $"[{Plugin.PluginName}] Discord Webhook 推送测试成功 ({DateTime.Now:yyyy-MM-dd HH:mm:ss})").ConfigureAwait(false);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    private void PlaySystemBeepNonBlocking()
    {
        _ = Task.Run(() =>
        {
            try
            {
                _ = MessageBeep(MbIconExclamation);
                _ = Beep(880, 180);
                _ = Beep(1175, 240);
            }
            catch (Exception ex)
            {
                _log.Debug(ex, "System beep invocation failed.");
            }
        });
    }

    private async Task<bool> SendTelegramInternalAsync(string botToken, string chatId, string text)
    {
        try
        {
            var url = $"https://api.telegram.org/bot{botToken}/sendMessage";
            var payloadJson = JsonSerializer.Serialize(new
            {
                chat_id = chatId,
                text,
            });

            using var content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(url, content).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                _log.Warning($"Telegram push returned HTTP {(int)response.StatusCode}: {body}");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Telegram push request failed.");
            return false;
        }
    }

    private async Task<bool> SendDiscordInternalAsync(string webhookUrl, string text)
    {
        try
        {
            var payloadJson = JsonSerializer.Serialize(new
            {
                content = text,
            });

            using var content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(webhookUrl, content).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                _log.Warning($"Discord webhook push returned HTTP {(int)response.StatusCode}: {body}");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Discord webhook push request failed.");
            return false;
        }
    }

    [DllImport("user32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint uType);

    [DllImport("kernel32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Beep(uint dwFreq, uint dwDuration);
}
