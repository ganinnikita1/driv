# Установщик driv

Для сборки нужны Windows, PowerShell и [Inno Setup 6.7.4](https://jrsoftware.org/inno-setup/downloads). Из корня проекта выполните

```powershell
.\build.ps1
.\installer\build.ps1
```

Рядом с `driv.exe` появится `driv-<версия>-Setup.exe`. Для установки достаточно этого файла. Номер версии берётся из EXE, значок — из `src\driv.ico`. Сборка не добавляет цифровую подпись.

Если компилятор находится вне стандартных каталогов, укажите путь к нему. Папки результата и промежуточного PNG тоже можно выбрать.

```powershell
.\installer\build.ps1 -Compiler 'D:\Inno Setup 6\ISCC.exe' -OutputDirectory .\dist -IntermediateDirectory .\obj
```

## Установка и обновление

Запустите установщик в своём профиле Windows 10 или 11 с .NET Framework 4.8 либо 4.8.1. Приложение появится в меню «Пуск». Ярлык на рабочем столе можно добавить по желанию. Перед обновлением или удалением закройте driv. Если включён автопоиск, выберите «Выход» в меню значка driv в области уведомлений. Для обновления запустите новую версию установщика. Программа останется в `%LOCALAPPDATA%\Programs\driv`. Для удаления откройте «Параметры» → «Приложения» и выберите driv. Резервные копии в `%LOCALAPPDATA%\DriverScope\Backups` сохранятся.

## Фоновая проверка драйверов

По умолчанию фоновая проверка выключена. Если выбрать интервал 1, 6, 12 или 24 часа, driv запишет его в `HKCU\Software\driv\WatchHours` и добавит в `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` параметр `drivWatch`. При входе в Windows запустится команда `"полный путь к driv.exe" --watch`. Службы и задания планировщика не создаются.

Фоновую проверку можно включить у одной копии driv в профиле Windows. Перед переносом программы в другую папку выключите проверку, затем включите её из новой папки. При выключении или удалении приложения запись автозапуска и интервал удаляются только при совпадении команды с путём этой копии. Настройка оформления сохраняется.

## Проверка установщика

Для проверки в отдельной виртуальной машине без запуска приложения после установки выполните

```powershell
$version = [version](Get-Item '.\driv.exe').VersionInfo.FileVersion
$release = if ($version.Revision -eq 0) { $version.ToString(3) } else { $version.ToString() }
$setup = ".\driv-$release-Setup.exe"
$options = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
$process = Start-Process -WindowStyle Hidden -FilePath $setup -ArgumentList $options -Wait -PassThru
if ($process.ExitCode -ne 0) { throw "Setup failed ($($process.ExitCode))" }
$installed = Join-Path $env:LOCALAPPDATA 'Programs\driv\driv.exe'
if ((Get-FileHash $installed).Hash -ne (Get-FileHash .\driv.exe).Hash) { throw 'EXE mismatch' }
```

Для сравнения хешей положите рядом с установщиком исходный `driv.exe` той же сборки.
