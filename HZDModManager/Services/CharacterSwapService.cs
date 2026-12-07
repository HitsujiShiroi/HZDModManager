using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HZDModManager.Services
{
    public record NpcCharacterOption(string DisplayName, string Role, string Uuid);

    public class CharacterSwapService
    {
        public static List<NpcCharacterOption> GetAvailableCharacters() => new()
        {
            new("Aloy (Original / Restaurar)", "Protagonista por defecto", ""),
            new("Rost", "Padrastro Nora", "7a8b1c40-2d9e-4f1a-8b3c-109283746501"),
            new("Erend", "Capitán de la Vanguardia Oseram", "8b9c2d51-3e0f-4a2b-9c4d-210394857602"),
            new("Nil", "Cazador de bandidos Carja", "9c0d3e62-4f1a-4b3c-0d5e-321405968703"),
            new("Talanah Khane Padish", "Zorzal de la Logia de Cazadores", "0d1e4f73-5a2b-4c4d-1e6f-432516079804"),
            new("Sylens", "Investigador Banuk", "1e2f5a84-6b3c-4d5e-2f7a-543627180905"),
            new("Varl", "Guerrero Nora", "2f3a6b95-7c4d-4e6f-3a8b-654738291006"),
            new("Petra Forgewoman", "Herrera Oseram", "3a4b7c06-8d5e-4f7a-4b9c-765849302107"),
            new("Avad", "Rey Sol de Meridiana", "4b5c8d17-9e6f-4a8b-5c0d-876950413208"),
            new("Elisabet Sobeck", "Creadora de Zero Dawn", "5c6d9e28-0f7a-4b9c-6d1e-987061524309")
        };

        public string? FindGameplayTweaksIni(string? gameRootPath)
        {
            if (string.IsNullOrWhiteSpace(gameRootPath) || !Directory.Exists(gameRootPath))
                return null;

            string[] candidates =
            {
                Path.Combine(gameRootPath, "GameplayTweaks.ini"),
                Path.Combine(gameRootPath, "HZDGameplayTweaks.ini"),
                Path.Combine(gameRootPath, "mods", "GameplayTweaks.ini")
            };

            return candidates.FirstOrDefault(File.Exists);
        }

        public bool ApplyCharacterSwap(string gameRootPath, NpcCharacterOption character, out string statusMessage)
        {
            string? iniPath = FindGameplayTweaksIni(gameRootPath);
            if (iniPath == null)
            {
                statusMessage = "No se encontró GameplayTweaks.ini en la carpeta del juego. Instala 'HZD Gameplay Tweaks' primero para usar Character Swap.";
                return false;
            }

            try
            {
                var lines = File.ReadAllLines(iniPath).ToList();
                bool updated = false;

                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].TrimStart().StartsWith("PlayerModelUUID", StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = string.IsNullOrEmpty(character.Uuid)
                            ? ";PlayerModelUUID="
                            : $"PlayerModelUUID={character.Uuid}";
                        updated = true;
                        break;
                    }
                }

                if (!updated)
                {
                    lines.Add("");
                    lines.Add("[CharacterSwap]");
                    lines.Add(string.IsNullOrEmpty(character.Uuid)
                        ? ";PlayerModelUUID="
                        : $"PlayerModelUUID={character.Uuid}");
                }

                File.WriteAllLines(iniPath, lines);
                statusMessage = string.IsNullOrEmpty(character.Uuid)
                    ? "Apariencia restaurada a Aloy original en GameplayTweaks.ini."
                    : $"Character Swap aplicado: {character.DisplayName} ({character.Role}). Equipa el atuendo indicado en el juego.";
                return true;
            }
            catch (Exception ex)
            {
                statusMessage = $"Error al escribir en GameplayTweaks.ini: {ex.Message}";
                return false;
            }
        }
    }
}