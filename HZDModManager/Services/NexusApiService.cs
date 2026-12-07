using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HZDModManager.Services
{
    public sealed record NexusDownloadProgress(long BytesReceived, long? TotalBytes);
    public sealed record NexusDownloadResult(string ArchivePath, int ModId, int FileId);

    public class NexusApiService
    {
        private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
        private static readonly ProductInfoHeaderValue UserAgent = new("HZDModManager", "1.0.0");

        /// <summary>
        /// Abre el navegador en Nexus Mods para que el usuario pulse "Authorise" y devuelve su API Key automáticamente.
        /// </summary>
        public async Task<string> ConnectWithSsoAsync(CancellationToken cancellationToken = default)
        {
            string uuid = Guid.NewGuid().ToString();
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri("wss://sso.nexusmods.com"), cancellationToken);

            // 1. Enviar solicitud de sesión SSO
            string initPayload = JsonSerializer.Serialize(new
            {
                id = uuid,
                appid = "hzd-mod-manager",
                protocol = 2
            });
            await ws.SendAsync(Encoding.UTF8.GetBytes(initPayload), WebSocketMessageType.Text, true, cancellationToken);

            // 2. Abrir navegador para que el usuario autorice con 1 clic
            string authUrl = $"https://www.nexusmods.com/sso?id={uuid}&application=hzd-mod-manager";
            Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

            // 3. Esperar respuesta con la API Key
            var buffer = new byte[4096];
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

            while (ws.State == WebSocketState.Open)
            {
                var result = await ws.ReceiveAsync(buffer, timeoutCts.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;

                string message = Encoding.UTF8.GetString(buffer, 0, result.Count);
                using var doc = JsonDocument.Parse(message);
                var root = doc.RootElement;

                if (root.TryGetProperty("success", out var successProp) && successProp.GetBoolean() &&
                    root.TryGetProperty("data", out var dataProp) &&
                    dataProp.TryGetProperty("api_key", out var keyProp))
                {
                    string? apiKey = keyProp.GetString();
                    if (!string.IsNullOrWhiteSpace(apiKey))
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
                        return apiKey;
                    }
                }
            }

            throw new InvalidOperationException("No se recibió autorización desde Nexus Mods.");
        }

        public async Task<string> ValidateApiKeyAsync(string apiKey, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("Introduce una API Key de Nexus Mods.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.nexusmods.com/v1/users/validate.json");
            request.Headers.TryAddWithoutValidation("apikey", apiKey.Trim());
            request.Headers.UserAgent.Add(UserAgent);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                    ? "La API Key de Nexus Mods no es válida o ha expirado."
                    : $"Nexus Mods respondió con HTTP {(int)response.StatusCode} al validar la API Key.");

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            JsonElement root = document.RootElement;
            string? username = root.TryGetProperty("name", out JsonElement name) ? name.GetString() : null;
            username ??= root.TryGetProperty("username", out JsonElement userName) ? userName.GetString() : null;
            if (string.IsNullOrWhiteSpace(username))
                throw new InvalidDataException("Nexus Mods validó la clave, pero no devolvió el nombre de usuario.");
            return username;
        }

        public async Task<NexusDownloadResult> DownloadFromNxmAsync(string nxmUrl, string apiKey,
            IProgress<NexusDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("MISSING_API_KEY");
            if (!Uri.TryCreate(nxmUrl, UriKind.Absolute, out Uri? uri) ||
                !uri.Scheme.Equals("nxm", StringComparison.OrdinalIgnoreCase) ||
                !uri.Host.Equals("horizonzerodawn", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("El enlace NXM no corresponde a Horizon Zero Dawn.");

            string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 4 || !segments[0].Equals("mods", StringComparison.OrdinalIgnoreCase) ||
                !segments[2].Equals("files", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(segments[1], out int modId) || modId <= 0 ||
                !int.TryParse(segments[3], out int fileId) || fileId <= 0)
                throw new InvalidOperationException("Formato de enlace NXM no reconocido.");

            string[] temporaryParameters = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
            string? key = GetNxmParameter(temporaryParameters, "key");
            string? expires = GetNxmParameter(temporaryParameters, "expires");
            var queryParameters = new List<string>();
            if (!string.IsNullOrWhiteSpace(key))
                queryParameters.Add($"key={Uri.EscapeDataString(key)}");
            if (!string.IsNullOrWhiteSpace(expires))
                queryParameters.Add($"expires={Uri.EscapeDataString(expires)}");
            string query = queryParameters.Count > 0 ? $"?{string.Join("&", queryParameters)}" : string.Empty;
            string apiEndpoint = $"https://api.nexusmods.com/v1/games/horizonzerodawn/mods/{modId}/files/{fileId}/download_link.json{query}";

            using var apiTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            apiTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Get, apiEndpoint);
            request.Headers.TryAddWithoutValidation("apikey", apiKey.Trim());
            request.Headers.UserAgent.Add(UserAgent);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, apiTimeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                string errorDetail = response.StatusCode == System.Net.HttpStatusCode.Forbidden
                    ? "Nexus Mods rechazó la descarga. Verifica tu API Key, los parámetros temporales del enlace y los permisos de tu cuenta."
                    : $"Error de Nexus API ({(int)response.StatusCode}).";
                throw new InvalidOperationException(errorDetail);
            }

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(apiTimeout.Token));
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0 ||
                !document.RootElement[0].TryGetProperty("URI", out JsonElement downloadUriElement))
                throw new InvalidDataException("Nexus Mods no devolvió un enlace de descarga válido.");
            string? downloadUrl = downloadUriElement.GetString();
            if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? downloadUri) || downloadUri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Nexus Mods devolvió una URL de descarga no válida.");

            string tempDir = Path.Combine(Path.GetTempPath(), "HZDModManager_NXM");
            string downloadDirectory = Path.Combine(tempDir, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(downloadDirectory);
            string fileName = Path.GetFileName(downloadUri.LocalPath);
            if (string.IsNullOrWhiteSpace(fileName))
                fileName = $"nexus_mod_{modId}_{fileId}.zip";
            string destinationPath = Path.Combine(downloadDirectory, fileName);

            bool downloadCompleted = false;
            try
            {
                using var downloadRequest = new HttpRequestMessage(HttpMethod.Get, downloadUri);
                downloadRequest.Headers.UserAgent.Add(UserAgent);
                using var downloadResponse = await Http.SendAsync(downloadRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                downloadResponse.EnsureSuccessStatusCode();
                long? totalBytes = downloadResponse.Content.Headers.ContentLength;
                await using Stream input = await downloadResponse.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                byte[] buffer = new byte[81920];
                long received = 0;
                int bytesRead;
                while ((bytesRead = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    received += bytesRead;
                    progress?.Report(new NexusDownloadProgress(received, totalBytes));
                }

                downloadCompleted = true;
                return new NexusDownloadResult(destinationPath, modId, fileId);
            }
            finally
            {
                if (!downloadCompleted)
                {
                    FileSystemSafety.DeleteFile(destinationPath);
                    try { Directory.Delete(downloadDirectory, recursive: false); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        ModManagerLogger.LogError("cleanup-partial-nexus-download", ex);
                    }
                }
            }
        }

        private static string? GetNxmParameter(IEnumerable<string> parameters, string name)
        {
            string? parameter = parameters.FirstOrDefault(value =>
                value.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase));
            if (parameter == null)
                return null;
            string value = parameter[(parameter.IndexOf('=') + 1)..].Replace('+', ' ');
            return Uri.UnescapeDataString(value);
        }
    }
}