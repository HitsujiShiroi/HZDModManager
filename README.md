<p align="center">
  <img src="docs/screenshots/banner.png" alt="HZD Mod Manager Banner" width="100%" />
</p>

<h1 align="center">HZD Mod Manager</h1>

<p align="center">
  <strong>Gestor de mods para Horizon Zero Dawn Complete Edition (PC, DX12)</strong><br>
  <em>Mod manager for Horizon Zero Dawn Complete Edition (PC, DX12)</em>
</p>

<p align="center">
  <a href="https://github.com/HitsujiShiroi/HZDModManager/releases/latest">
    <img src="https://img.shields.io/badge/Release-v1.0.0-E57A1F?style=for-the-badge&logo=github" alt="Release v1.0.0" />
  </a>
  <img src="https://img.shields.io/badge/Game_Version-v1.0.11.14_(Decima)-2B6CB0?style=for-the-badge" alt="Game Version v1.0.11.14" />
  <img src="https://img.shields.io/badge/.NET-8.0_WPF-512BD4?style=for-the-badge&logo=dotnet" alt=".NET 8.0" />
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-MIT-2F855A?style=for-the-badge" alt="License MIT" />
  </a>
</p>

<p align="center">
  <a href="https://github.com/HitsujiShiroi/HZDModManager/releases/latest"><strong>⬇️ Descargar v1.0.0 / Download v1.0.0</strong></a> •
  <a href="#español">🇪🇸 Español</a> •
  <a href="#english">🇺🇸 English</a> •
  Autor / Author: <a href="https://github.com/HitsujiShiroi"><strong>@HitsujiShiroi</strong></a>
</p>

## Capturas de pantalla / Screenshots

| Mods — Tribal Theme | Inspector — Focus Theme |
| :---: | :---: |
| ![Mods Tribal](docs/screenshots/mods-tribal.png) | ![Mods Focus](docs/screenshots/mods-focus.png) |

| Cauldron Theme | Profiles & Preview |
| :---: | :---: |
| ![Mods Cauldron](docs/screenshots/mods-cauldron.png) | ![Profiles](docs/screenshots/profiles.png) |

| Conflict Diagnostics | Cauldron Toolkit |
| :---: | :---: |
| ![Conflicts](docs/screenshots/conflicts.png) | ![Cauldron](docs/screenshots/cauldron.png) |

| Settings & Nexus Mods | About & Shortcuts |
| :---: | :---: |
| ![Settings](docs/screenshots/settings.png) | ![Info Card](docs/screenshots/info-card.png) |

---

## Español

### Descripción

HZD Mod Manager es una herramienta fan-made para importar, organizar, diagnosticar y desplegar mods de *Horizon Zero Dawn Complete Edition* para PC. La interfaz está disponible en español e inglés.

### Características

- Despliegue de mods `.bin` en `Packed_DX12` con nombres ordenados mediante el prefijo `Patch_###_`.
- **VanillaGuard** protege los archivos originales del juego durante las operaciones del gestor, incluido `ShaderLocationDB.bin`.
- **Diagnóstico automático de mods** para detectar cierres y conflictos de combinación, probar ajustes de orden de carga y crear los perfiles `Diagnostico - Estables` y `Diagnostico - Alternativos` cuando corresponda.
- **Caldero**: empaquetador de mods, validador/inspector de archivos `.bin` y fusionador de paquetes `.hzdmod`.
- Integración con **Nexus Mods** mediante API Key y enlaces `nxm://`.
- Temas visuales dinámicos (*Tribal*, *Focus*, *Cauldron*), controles de música y efectos de sonido, y localización en español e inglés.

### Requisitos

- Windows 10 u 11 de 64 bits.
- **.NET 8.0 Desktop Runtime (x64)**.
- Microsoft Visual C++ Redistributable (x64), opcional para componentes auxiliares.

### Instalación rápida

1. Descarga y extrae [`HZDModManager_v1.0.0.zip`](https://github.com/HitsujiShiroi/HZDModManager/releases/latest) en una carpeta fuera de la instalación del juego y de `Packed_DX12`.
2. Si falta algún requisito, ejecuta `Instalar_Requisitos.bat`.
3. Abre `HZDModManager.exe` y, en **Ajustes**, confirma la ruta de *Horizon Zero Dawn Complete Edition* (debe contener `HorizonZeroDawn.exe` y `Packed_DX12`).

### Uso básico

1. Añade mods desde **Mods** o arrastra y suelta archivos (`.bin`, `.zip`, `.7z`, `.rar`) directamente sobre la ventana.
2. Activa los mods que quieras usar. Para investigar cierres o conflictos, ejecuta **Diagnosticar mods** en **Conflictos** y revisa los perfiles automáticos resultantes.
3. Pulsa **Aplicar y jugar** para desplegar la selección y abrir el juego.
4. Usa **Restaurar Vanilla** para retirar los archivos gestionados y volver al estado original protegido por el gestor.

### Aviso legal

Esta es una herramienta fan-made, no oficial y no afiliada a Guerrilla Games ni a Sony Interactive Entertainment. *Horizon Zero Dawn* y sus elementos relacionados son propiedad de sus respectivos titulares. Todos los derechos corresponden a Guerrilla Games y Sony Interactive Entertainment.

---

## English

### Overview

HZD Mod Manager is a fan-made tool to import, organize, diagnose, and deploy mods for *Horizon Zero Dawn Complete Edition* on PC. The interface is available in English and Spanish.

### Features

- Deploys `.bin` mods to `Packed_DX12` using ordered `Patch_###_` filenames.
- **VanillaGuard** protects original game files during manager operations, including `ShaderLocationDB.bin`.
- **Automatic mod diagnostics** detect game exits and combination conflicts, test load-order adjustments, and create the `Diagnostico - Estables` and `Diagnostico - Alternativos` profiles when applicable.
- **Cauldron**: mod packager, `.bin` validator/inspector, and `.hzdmod` package merger.
- **Nexus Mods** integration with an API key and `nxm://` links.
- Dynamic visual themes (*Tribal*, *Focus*, *Cauldron*), music and sound-effect controls, and Spanish/English localization.

### Requirements

- 64-bit Windows 10 or Windows 11.
- **.NET 8.0 Desktop Runtime (x64)**.
- Microsoft Visual C++ Redistributable (x64), optional for auxiliary components.

### Quick installation

1. Download and extract [`HZDModManager_v1.0.0.zip`](https://github.com/HitsujiShiroi/HZDModManager/releases/latest) to a folder outside the game installation and `Packed_DX12`.
2. If a requirement is missing, run `Instalar_Requisitos.bat`.
3. Open `HZDModManager.exe` and confirm the *Horizon Zero Dawn Complete Edition* path in **Settings** (it must contain `HorizonZeroDawn.exe` and `Packed_DX12`).

### Basic use

1. Add mods from the **Mods** tab or drag and drop files (`.bin`, `.zip`, `.7z`, `.rar`) directly onto the window.
2. Enable the mods you want. To investigate crashes or conflicts, run **Diagnose mods** in **Conflicts** and review any generated profiles.
3. Click **Apply and Play** to deploy the selected mods and launch the game.
4. Use **Restore Vanilla** to remove manager-controlled files and return to the original state protected by the manager.

### Legal notice

This is an unofficial fan-made tool and is not affiliated with Guerrilla Games or Sony Interactive Entertainment. *Horizon Zero Dawn* and all related elements are the property of their respective owners. All rights belong to Guerrilla Games and Sony Interactive Entertainment.