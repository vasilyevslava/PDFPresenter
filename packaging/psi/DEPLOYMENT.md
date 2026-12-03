# PDFPresenter 0.1.5 для ПСИ

PDFPresenter открывает PDF для чтения и показывает страницы на выбранном экране. Отдельное окно докладчика показывает текущую и следующую страницы и таймер. Доступны переход по номеру, масштабирование и перетягивание увеличенной страницы. Локальные PDF можно показывать без подключения к сети.

## Установка и обнаружение

**Windows 11 x64 и ARM64.** Запустить EXE своей архитектуры от SYSTEM или из административной консоли. Приложение установится в Program Files. Пользователи открывают его через ярлык «PDFPresenter» или «Открыть с помощью». Тихий режим не запускает приложение и не перезагружает Windows.

```powershell
& '.\PDFPresenter-Setup-Corporate-x64.exe' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG
& '.\PDFPresenter-Setup-Corporate-arm64.exe' /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG
```

Для обнаружения проверить машинную запись `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PDFPresenter-Corporate_is1` в 64-битном представлении реестра, а также версию `PdfPresenter.exe` в Program Files. Для тихого удаления взять путь из `QuietUninstallString` этой записи и добавить `/NORESTART`. Обновление выполняется новым корпоративным установщиком после завершения приложения. Перед переходом со старой установки в профиле удалите её штатным деинсталлятором в соответствующей учётной записи.

**macOS 14+ на Apple Silicon.** Передать PKG в MDM или запустить из административной консоли. Пакет размещает приложение в `/Applications/PDFPresenter.app`. Для обнаружения проверить версию приложения и квитанцию установки. Обновление выполняется установкой нового пакета. Для удаления переместить приложение в корзину, затем удалить квитанцию.

```sh
sudo installer -pkg PDFPresenter-Corporate-macOS-arm64.pkg -target /
pkgutil --pkg-info app.pdfpresenter.desktop.installer
sudo pkgutil --forget app.pdfpresenter.desktop.installer
```

## Подпись и повторная проверка

Сборка Windows запускается из `packaging/windows/build.ps1 -Corporate` с .NET 10 SDK, Python 3.9+ и Inno Setup. Если сертификат доступен через хранилище Windows, укажите `-SigningThumbprint` и корпоративный `-TimestampServer` (HTTPS). `signtool.exe` должен быть доступен через PATH. Проверить Authenticode у установленного `PdfPresenter.exe`, деинсталлятора и обоих EXE.

Сборка macOS запускается через `bash packaging/macos/build.sh --corporate`. Для подписанной поставки задать `PDFPRESENTER_MAC_APPLICATION_IDENTITY`, `PDFPRESENTER_MAC_INSTALLER_IDENTITY` и `PDFPRESENTER_MAC_NOTARY_PROFILE`. Использовать сертификаты Developer ID и профиль `notarytool` из связки ключей. На чистом Mac проверить PKG, нотариальный билет и запуск приложения через Gatekeeper.

Сверить `SHA256SUMS.txt` перед установкой. После переподписи или пересборки пересчитать хеши и привязать протокол к новым файлам. `LICENSE.txt` содержит проект условий внутреннего использования для согласования с правообладателем.

## Опубликованные файлы для предварительного просмотра

Версия 0.1.4 доступна на GitHub.

- [Windows 11 x64](https://github.com/vasilyevslava/PDFPresenter/releases/download/v0.1.4/PDFPresenter-Setup-x64.exe)
- [Windows 11 ARM64](https://github.com/vasilyevslava/PDFPresenter/releases/download/v0.1.4/PDFPresenter-Setup-arm64.exe)
- [macOS 14+ Apple Silicon, DMG](https://github.com/vasilyevslava/PDFPresenter/releases/download/v0.1.4/PDFPresenter-macOS-14plus-AppleSilicon.dmg)
