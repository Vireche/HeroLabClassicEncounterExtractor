@echo off
setlocal
cd /d "%~dp0"
if not exist "artifacts" mkdir "artifacts"
"%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /platform:x86 /out:"artifacts\Decoder32.exe" "src\ClassicConverter\Decoder32.cs"
if errorlevel 1 exit /b 1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /reference:"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\System.IO.Compression.dll" /reference:"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\System.IO.Compression.FileSystem.dll" /out:"artifacts\HlcConvert.exe" "src\ClassicConverter\Program.cs"
if errorlevel 1 exit /b 1
dotnet publish "src\HlcExtractor\HlcExtractor.csproj" -c Release -o "artifacts"
if errorlevel 1 exit /b 1
dotnet publish "src\HloUploader\HloUploader.csproj" -c Release -o "artifacts\uploader"
if errorlevel 1 exit /b 1
echo Build complete: artifacts\HlcExtractor.exe and artifacts\uploader\HloUploader.exe
