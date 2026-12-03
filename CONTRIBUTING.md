# Разработка BeatInsight

Для сборки нужны .NET SDK, PowerShell 7 и установленный Beat Saber 1.40.8
или 1.44.1 с BSIPA и BSML. Требования к версиям зависимостей перечислены
в [README](README.md#установка).

Скопируйте `paths.example.props` в `paths.props` в корне репозитория и заполните
`GameRoot`. Этот файл исключён из Git. Для отдельных запусков можно передать
`-GameRoot` скрипту или задать `BEATINSIGHT_GAME_ROOT`. По умолчанию отчёты и
сборки сохраняются в `.local`. Чтобы вынести сборки отдельно, задайте
`LocalBuildRoot` в `paths.props` или `BEATINSIGHT_BUILD_ROOT`. Например,
`obj/_build` внутри проекта. Отчёты и резервные копии продолжают использовать
`LocalArtifactsRoot`. Явный `-OutputDirectory` в `Build-Mod.ps1` задаёт каталог
пакета для конкретного запуска.

Запускайте команды из корня репозитория в PowerShell 7:

```powershell
./tools/Build-Mod.ps1
./tools/Test-GameTargets.ps1
```

`Build-Mod` определяет версию игры и собирает архив с каталогами `Plugins`
и `Libs`. `Test-GameTargets` запускает проверки ядра, меню, памяти и игровых
сборок, затем проверяет пакет. Повторите проверку для каждого целевого экземпляра
игры через `-GameRoot`. Скрипты работают без запуска игры.

- [Density API v1](docs/density-api.md) для интеграции с другими модами.
- [Игровая диагностика](docs/runtime-diagnostics.md) для проверки поведения в игре.
