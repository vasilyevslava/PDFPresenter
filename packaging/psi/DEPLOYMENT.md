# PDFPresenter для ПСИ

Для Windows 0.2.0 используйте [отдельную инструкцию](../windows/NATIVE.md). Единый пакет автоматически выбирает архитектуру и обновляет корпоративную установку. Устанавливать .NET и предварительно удалять 0.1.5 или 0.1.6 не требуется.

## Прежняя поставка Windows 0.1.6 и macOS 0.1.5

PDFPresenter открывает PDF для чтения и показывает страницы на выбранном экране. Отдельное окно докладчика показывает текущую и следующую страницы и таймер. Доступны переход по номеру, масштабирование и перетягивание увеличенной страницы. Локальные PDF можно показывать без подключения к сети.

## Выбор архитектуры

В релизе v0.1.6-psi.1 пакет x64 требует ОС x64. Для Windows 11 ARM64 с эмуляцией x64 используйте отдельную пересборку x64compatible с внешним Runtime x64. При наличии только Runtime ARM64 используйте нативный пакет ARM64 соответствующей версии. Не назначайте два варианта одному устройству. Они используют одну машинную регистрацию.

## Переход на Windows 0.1.6

1. В каталоге приложений задайте отдельную обязательную зависимость от [Microsoft .NET Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) той же архитектуры. Приложение использует Microsoft.NETCore.App версии не ниже 10.0.16 в ветке 10.0 (LatestPatch). Поставщик системной среды отвечает за обновления. Установщик приложения не проверяет наличие среды и не загружает её. Без подходящей версии приложение не запустится.
2. Проверьте `dotnet --list-runtimes` через dotnet.exe нужной архитектуры. SDK и Windows Desktop Runtime для приложения не требуются. Для Intel/AMD выберите x64.
3. Завершите PDFPresenter и удалите прежнюю автономную копию штатно через QuietUninstallString. Проверьте, что в каталоге приложения не осталось DLL старой среды. Установщик прервёт установку при обнаружении coreclr, hostfxr или библиотек из замечаний ПСИ.
4. Установите корпоративный EXE, проверьте DisplayVersion 0.1.6, открытие PDF и показ. Повторите сканирование пакета и целевого компьютера. Старая системная среда проверяется и обновляется отдельно.

## Установка и обнаружение

**Windows 11 от 21H2 (22000), x64 и ARM64.** Запустить EXE своей архитектуры от SYSTEM или из административной консоли. Приложение установится в Program Files. Пользователи открывают его через ярлык «PDFPresenter» или «Открыть с помощью». Тихий режим не запускает приложение и не перезагружает Windows.

```powershell
& '.\PDFPresenter-Setup-Corporate-x64.exe' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG
& '.\PDFPresenter-Setup-Corporate-arm64.exe' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG
```

Для обнаружения проверить машинную запись `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PDFPresenter-Corporate_is1` в 64-битном представлении реестра, а также версию `PdfPresenter.exe` в Program Files. Для тихого удаления взять путь из `QuietUninstallString` этой записи и добавить `/NORESTART`. Обновление выполняется новым корпоративным установщиком после завершения приложения. Перед переходом со старой установки в профиле удалите её штатным деинсталлятором в соответствующей учётной записи.

**Windows 10 от 20H2, сборка 19042.** Для ПСИ доступны отдельные EXE с теми же командами обнаружения и удаления. В корпоративном каталоге назначать их устройствам с Windows 10 и соответствующей архитектурой. В пересобранных пакетах минимальная версия 19042 одинакова для всех EXE. Перед развёртыванием на каждой целевой версии проверить установку, запуск, открытие PDF и показ. Windows 10 20H2, 21H1 и 21H2, включая LTSC 2021, считаются экспериментальными. Для корпоративной эксплуатации 22H2 проверить наличие обновлений ESU. Avalonia указывает поддержку Windows 10 22H2 x64 на уровне best effort. Пакет ARM64 экспериментальный и требует отдельного прогона на Windows 10 ARM64. [Требования Avalonia](https://docs.avaloniaui.net/docs/supported-platforms) · [Microsoft ESU](https://learn.microsoft.com/windows/whats-new/enable-extended-security-updates)

```powershell
& '.\PDFPresenter-Setup-Corporate-Windows10-x64.exe' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG
& '.\PDFPresenter-Setup-Corporate-Windows10-arm64.exe' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG
```

**macOS 14+ на Apple Silicon.** Передать PKG в MDM или запустить из административной консоли. Пакет размещает приложение в `/Applications/PDFPresenter.app`. Для обнаружения проверить версию приложения и квитанцию установки. Обновление выполняется установкой нового пакета. Для удаления переместить приложение в корзину, затем удалить квитанцию.

```sh
sudo installer -pkg PDFPresenter-Corporate-macOS-arm64.pkg -target /
pkgutil --pkg-info app.pdfpresenter.desktop.installer
sudo pkgutil --forget app.pdfpresenter.desktop.installer
```

## Подпись и повторная проверка

Сборка Windows запускается из `packaging/windows/build.ps1 -Corporate` с .NET 10 SDK, Python 3.9+ и Inno Setup. Для вариантов Windows 10 добавить `-Windows10`. Если сертификат доступен через хранилище Windows, укажите `-SigningThumbprint` и корпоративный `-TimestampServer` (HTTPS). `signtool.exe` должен быть доступен через PATH. Проверить Authenticode у установленного `PdfPresenter.exe`, деинсталлятора и установочных EXE.

Сборка macOS запускается через `bash packaging/macos/build.sh --corporate`. Для подписанной поставки задать `PDFPRESENTER_MAC_APPLICATION_IDENTITY`, `PDFPRESENTER_MAC_INSTALLER_IDENTITY` и `PDFPRESENTER_MAC_NOTARY_PROFILE`. Использовать сертификаты Developer ID и профиль `notarytool` из связки ключей. На чистом Mac проверить PKG, нотариальный билет и запуск приложения через Gatekeeper.

Для распространения DMG запустить `bash packaging/macos/build.sh --signed-dmg` с `PDFPRESENTER_MAC_APPLICATION_IDENTITY` и `PDFPRESENTER_MAC_NOTARY_PROFILE`. Приложение и DMG получают подпись Developer ID, проходят нотариализацию, прикрепление билета и проверку Gatekeeper до выдачи файлов. Подпись ad hoc предназначена для локальных проверок. Если Gatekeeper показывает предупреждение при первом открытии старой сборки, для корпоративного распространения требуется заново собрать и передать подписанный пакет. [Нотариализация Apple](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution)

Сверить `SHA256SUMS.txt` перед установкой. После переподписи или пересборки пересчитать хеши и привязать протокол к новым файлам. `LICENSE.txt` содержит проект условий внутреннего использования для согласования с правообладателем.

## Опубликованные файлы для предварительного просмотра

Версия 0.1.4 доступна на GitHub. Опубликованные EXE этой версии требуют Windows 11.

- [Windows 11 x64](https://github.com/vasilyevslava/PDFPresenter/releases/download/v0.1.4/PDFPresenter-Setup-x64.exe)
- [Windows 11 ARM64](https://github.com/vasilyevslava/PDFPresenter/releases/download/v0.1.4/PDFPresenter-Setup-arm64.exe)
- [macOS 14+ Apple Silicon, DMG](https://github.com/vasilyevslava/PDFPresenter/releases/download/v0.1.4/PDFPresenter-macOS-14plus-AppleSilicon.dmg)
