using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace HZDModManager.Services
{
    public static class NxmProtocolService
    {
        private const string PipeName = "HZDModManager_SingleInstance_IPC";

        public sealed record RegistrationResult(bool Success, bool WasUpdated, string Message);

        public static RegistrationResult RegisterProtocolInCurrentUser()
        {
            try
            {
                string? exePath = Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(exePath))
                    return new RegistrationResult(false, false, "No se pudo determinar la ruta actual de HZDModManager.exe.");

                const string protocolPath = @"Software\Classes\nxm";
                string expectedCommand = $"\"{exePath}\" \"%1\"";
                bool wasPreviouslyRegistered = false;
                bool executablePathChanged = false;
                using (RegistryKey? existingKey = Registry.CurrentUser.OpenSubKey(protocolPath))
                using (RegistryKey? existingCommandKey = existingKey?.OpenSubKey(@"shell\open\command"))
                {
                    string? existingCommand = existingCommandKey?.GetValue(string.Empty) as string;
                    wasPreviouslyRegistered = !string.IsNullOrWhiteSpace(existingCommand);
                    executablePathChanged = wasPreviouslyRegistered && !string.Equals(existingCommand, expectedCommand, StringComparison.OrdinalIgnoreCase);
                    if (string.Equals(existingCommand, expectedCommand, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existingKey?.GetValue("URL Protocol") as string, string.Empty, StringComparison.Ordinal))
                        return new RegistrationResult(true, false, "El protocolo nxm:// ya está registrado para esta ubicación.");
                }

                using RegistryKey rootKey = Registry.CurrentUser.CreateSubKey(protocolPath)
                    ?? throw new IOException("No se pudo crear la clave del protocolo nxm.");
                rootKey.SetValue(string.Empty, "URL:Nexus Mod Manager Protocol");
                rootKey.SetValue("URL Protocol", string.Empty, RegistryValueKind.String);
                using RegistryKey iconKey = rootKey.CreateSubKey("DefaultIcon")
                    ?? throw new IOException("No se pudo crear el icono del protocolo nxm.");
                iconKey.SetValue(string.Empty, $"\"{exePath}\",0");
                using RegistryKey commandKey = rootKey.CreateSubKey(@"shell\open\command")
                    ?? throw new IOException("No se pudo crear el comando del protocolo nxm.");
                commandKey.SetValue(string.Empty, expectedCommand);

                string message = executablePathChanged
                    ? "Se actualizó el protocolo nxm:// porque HZDModManager.exe cambió de ubicación."
                    : wasPreviouslyRegistered
                        ? "Se actualizó correctamente el registro del protocolo nxm://."
                        : "El protocolo nxm:// quedó registrado correctamente para el usuario actual.";
                return new RegistrationResult(true, executablePathChanged, message);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException or PlatformNotSupportedException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                ModManagerLogger.LogError("register-nxm-protocol", ex);
                return new RegistrationResult(false, false, $"No se pudo registrar nxm:// para el usuario actual: {ex.Message}");
            }
        }

        /// <summary>
        /// Intenta enviar un enlace nxm:// o archivo a una instancia ya abierta del gestor.
        /// </summary>
        public static async Task<bool> TryForwardArgumentToRunningInstanceAsync(string argument)
        {
            for (int attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                    await client.ConnectAsync(600);
                    using var writer = new StreamWriter(client) { AutoFlush = true };
                    await writer.WriteLineAsync(argument);
                    return true;
                }
                catch (TimeoutException)
                {
                    if (attempt < 7)
                        await Task.Delay(250);
                }
                catch (IOException ex)
                {
                    ModManagerLogger.LogError("forward-nxm-argument", ex);
                    if (attempt < 7)
                        await Task.Delay(250);
                }
            }

            return false;
        }

        /// <summary>
        /// Escucha enlaces nxm:// entrantes mientras el programa está abierto.
        /// </summary>
        public static void StartListening(Action<string> onArgumentReceived, CancellationToken token = default)
        {
            _ = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                        await server.WaitForConnectionAsync(token);
                        using var reader = new StreamReader(server);
                        string? line = await reader.ReadLineAsync();
                        if (!string.IsNullOrWhiteSpace(line))
                        {
                            onArgumentReceived(line);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
                    {
                        ModManagerLogger.LogError("listen-nxm-pipe", ex);
                        await Task.Delay(250, token);
                    }
                }
            }, token);
        }
    }
}