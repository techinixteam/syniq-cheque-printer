@echo off
rem Builds SyniqChequePrinter.exe (the program users get) and SyniqChequePrinterDiag.exe (console tests)
rem with the C# compiler that comes with .NET Framework 4.8. Output: out\
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
set CSC=%FW%\csc.exe
set WPF=%FW%\WPF
cd /d "%~dp0"
if not exist out mkdir out

"%CSC%" /nologo /target:exe /out:out\MakeIcon.exe /r:System.Drawing.dll tools\MakeIcon.cs src\Brand.cs src\BrandArt.cs || exit /b 1
out\MakeIcon.exe src\app.ico || exit /b 1

set REFS=/r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xml.dll /r:System.Management.dll /r:System.IO.Compression.dll /r:"%WPF%\PresentationCore.dll" /r:"%WPF%\PresentationFramework.dll" /r:"%WPF%\ReachFramework.dll" /r:"%WPF%\System.Printing.dll" /r:"%WPF%\WindowsBase.dll" /r:"%FW%\System.Xaml.dll"
set SRC=src\Program.cs src\Brand.cs src\BrandArt.cs src\BrandUi.cs src\Ipp.cs src\PdfSheet.cs src\LocalHelper.cs src\Settings.cs src\Spooler.cs src\PrinterCaps.cs src\Tickets.cs src\XpsLeaf.cs src\Printing.cs src\Agent.cs src\Installer.cs src\SetupForm.cs

"%CSC%" /nologo /target:winexe /optimize+ /out:out\SyniqChequePrinter.exe /main:Syniq.ChequePrinter.Program /win32manifest:src\app.manifest /win32icon:src\app.ico /resource:src\app.ico,Syniq.ChequePrinter.app.ico %REFS% %SRC% || exit /b 1
"%CSC%" /nologo /target:exe /optimize+ /out:out\SyniqChequePrinterDiag.exe /main:Syniq.ChequePrinter.Diag /win32manifest:src\app.manifest /resource:src\app.ico,Syniq.ChequePrinter.app.ico %REFS% %SRC% src\Diag.cs || exit /b 1
echo built: out\SyniqChequePrinter.exe out\SyniqChequePrinterDiag.exe
