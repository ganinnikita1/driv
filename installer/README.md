# Установщик driv

Для сборки нужны Windows, PowerShell и [Inno Setup 6.7.4](https://jrsoftware.org/inno-setup/downloads). Из корня проекта выполните

```powershell
.\build.ps1
.\installer\build.ps1
```

Для версии 4.0.0 рядом с `driv.exe` появится `driv-4.0.0-Setup.exe`. Для установки достаточно этого файла. Номер версии берётся из EXE, значок — из `src\driv.ico`. Сборка не добавляет цифровую подпись.

Если компилятор находится вне стандартных каталогов, укажите путь к нему. Папки результата и промежуточного PNG тоже можно выбрать.

```powershell
.\installer\build.ps1 -Compiler 'D:\Inno Setup 6\ISCC.exe' -OutputDirectory .\dist -IntermediateDirectory .\obj
```

## Установка и обновление

Запустите установщик в своём профиле Windows 10 или 11 с .NET Framework 4.8 либо 4.8.1. Приложение появится в меню «Пуск». Ярлык на рабочем столе можно добавить по желанию. Для обновления закройте driv и запустите новую версию установщика. Программа останется в `%LOCALAPPDATA%\Programs\driv`. Для удаления откройте «Параметры» → «Приложения» и выберите driv. Резервные копии в `%LOCALAPPDATA%\DriverScope\Backups` сохранятся.

Для проверки в отдельной виртуальной машине без запуска приложения после установки выполните

```powershell
$setup = '.\driv-4.0.0-Setup.exe'
$options = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
$process = Start-Process -WindowStyle Hidden -FilePath $setup -ArgumentList $options -Wait -PassThru
if ($process.ExitCode -ne 0) { throw "Setup failed ($($process.ExitCode))" }
$installed = Join-Path $env:LOCALAPPDATA 'Programs\driv\driv.exe'
if ((Get-FileHash $installed).Hash -ne (Get-FileHash .\driv.exe).Hash) { throw 'EXE mismatch' }
```

Для сравнения хешей положите рядом с установщиком исходный `driv.exe` той же сборки.
