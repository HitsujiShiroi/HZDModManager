@echo off
setlocal
set "DOTNET_URL=https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe"
set "VCREDIST_URL=https://aka.ms/vs/17/release/vc_redist.x64.exe"

echo ============================================================
echo HZD Mod Manager - Requirements installer
echo HZD Mod Manager - Instalador de requisitos
echo ============================================================
echo.

echo [1/2] Checking .NET 8 Desktop Runtime (x64)...
echo [1/2] Verificando .NET 8 Desktop Runtime (x64)...
dotnet --list-runtimes 2>nul | findstr /B /C:"Microsoft.WindowsDesktop.App 8." >nul
if not errorlevel 1 (
	echo .NET 8 Desktop Runtime is already installed. / Ya esta instalado.
	goto check_vcredist
)

echo .NET 8 Desktop Runtime is missing. Installing... / No esta instalado. Instalando...
where winget >nul 2>&1
if errorlevel 1 goto dotnet_browser
winget install --id Microsoft.DotNet.DesktopRuntime.8 -e --accept-package-agreements --accept-source-agreements
if not errorlevel 1 goto check_vcredist

:dotnet_browser
echo Automatic installation failed or winget is unavailable. Opening Microsoft's download page.
echo La instalacion automatica fallo o winget no esta disponible. Abriendo la descarga oficial.
start "" "%DOTNET_URL%"

:check_vcredist
echo.
echo [2/2] Checking Microsoft Visual C++ Redistributable (x64)...
echo [2/2] Verificando Microsoft Visual C++ Redistributable (x64)...
reg query "HKLM\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64" /v Installed 2>nul | findstr /R /C:"0x1" >nul
if not errorlevel 1 (
	echo Microsoft Visual C++ Redistributable is already installed. / Ya esta instalado.
	goto finished
)

echo Microsoft Visual C++ Redistributable is missing. Installing... / No esta instalado. Instalando...
where winget >nul 2>&1
if errorlevel 1 goto vcredist_browser
winget install --id Microsoft.VCRedist.2015+.x64 -e --accept-package-agreements --accept-source-agreements
if not errorlevel 1 goto finished

:vcredist_browser
echo Automatic installation failed or winget is unavailable. Opening Microsoft's download page.
echo La instalacion automatica fallo o winget no esta disponible. Abriendo la descarga oficial.
start "" "%VCREDIST_URL%"

:finished
echo.
echo Requirements check complete. / Verificacion de requisitos finalizada.
echo If a download opened, run the downloaded installer and restart the app.
echo Si se abrio una descarga, ejecuta el instalador descargado y vuelve a abrir la aplicacion.
echo.
pause
endlocal
