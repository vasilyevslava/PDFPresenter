# PDFPresenter

Приложение для показа PDF на дополнительном экране. Поддерживаемые сборки первой версии: Windows 11 x64 и ARM64, macOS 14+ на Apple Silicon.

## Сборка

Для разработки нужен .NET 10 SDK.

```sh
dotnet run --project PdfPresenter/PdfPresenter.csproj
```

На macOS команда `./packaging/macos/build.sh` создаёт локально подписанные `.app` и `.zip` в `artifacts/macos`. Чтобы проверить ассоциацию с PDF, переместите приложение в «Программы», запустите его один раз, затем выберите в Finder **Свойства → Открывать в приложении → PDFPresenter → Настроить для всех**.

На Windows команда `./packaging/windows/build.ps1` с установленным Inno Setup 6.3+ создаёт отдельные установщики для x64 и ARM64 в `artifacts/windows`. После установки для двойного клика выберите PDFPresenter приложением по умолчанию для `.pdf` в системных настройках.

Windows-сборки с ключом `-FrameworkDependent` требуют отдельно установленный [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) для нужной архитектуры.

## Управление показом

- Стрелки и Page Up / Page Down листают страницы.
- Цифры и Enter переводят на слайд с этим номером. Backspace удаляет последнюю цифру.
- Esc завершает показ, когда окно PDFPresenter в фокусе.
- «Компактно» уменьшает окно докладчика. Системная кнопка сворачивает его. Показ продолжается в обоих случаях.
