# KiBridge

Небольшая программа для Windows, которая разбирает поток кодов сканера. Граница скана задаётся в JSONC. Режим воспроизведения читает файл UTF-8 и выводит по одной строке JSON на каждый непустой скан. Пробелы, повторные сканы и ASCII GS сохраняются.

## Проверка без оборудования

Windows, .NET SDK 10. В корне репозитория выполните

```powershell
dotnet restore tests/Tests.csproj --locked-mode
dotnet format whitespace src/KiBridge.csproj --verify-no-changes --no-restore
dotnet format whitespace tests/Tests.csproj --verify-no-changes --no-restore
dotnet build tests/Tests.csproj -c Release --no-restore
dotnet run --project tests/Tests.csproj -c Release --no-build
```

При успехе тестовая программа печатает `PASS: 55 checks`. При ошибке она возвращает ненулевой код. Проверки не открывают порт, не нажимают клавиши и не меняют буфер обмена.

## Воспроизведение записи

```powershell
[IO.File]::WriteAllBytes("$PWD/replay.local.txt", [byte[]](65,13,10,66,13,10))
dotnet run --project src/KiBridge.csproj -c Release --no-build -- config.jsonc --replay replay.local.txt
```

В этом примере будут две строки с текстами `A` и `B`. Используйте ключ `--replay` при работе без сканера. В режиме с одним аргументом программа обращается к последовательному порту и направляет ввод в активное окно.

## Проверки в GitHub Actions

[Workflow](.github/workflows/ci.yml) запускается для push и pull request. Задача `Format and tests` выполняет команды выше на Windows. Вторая задача, `Gitleaks`, проверяет историю текущей ревизии на Linux. К стандартным правилам добавлено [правило для учебного маркера](.gitleaks.toml). Маркер состоит из префикса `KI_DEMO_` и 24 заглавных латинских букв или цифр. Настоящие ключи, рабочие настройки и записи со сканера в репозиторий не нужны.
