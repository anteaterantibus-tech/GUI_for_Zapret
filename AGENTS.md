# Правила проекта Zapret Control

Эти правила действуют для всех задач в этом репозитории.

## Язык и текст

- Все ответы пользователю, README, руководство и тексты интерфейса: по-русски.
- Никогда не использовать длинное тире (U+2014). Только дефис, запятую или двоеточие.

## Ярлык на рабочем столе

- Проект выпускается двумя линиями: `Zapret Control 1.x` с движком zapret 1.x и `Zapret Control 2.x` с движком zapret 2.x.
- Линия 1.x: ярлык `Zapret Control 1.x` ведёт на `release\1.x\ZapretControl-1.10.4-Portable.exe`.
- Линия 2.x: ярлык `Zapret Control 2.x` ведёт на `release\ZapretControl-<версия>-Portable.exe`.
- Ярлыки не должны вести на `dist\`, Setup.exe или установленную копию в `%LOCALAPPDATA%`.
- Реализация: `tools\update-shortcut.ps1` с параметром `-Name`. Его обязаны вызывать `make-portable.ps1`, `make-release.ps1` и `make-setup.ps1` (если не передан `-NoDesktopShortcut`).
- Установщик (`install.ps1`) не должен удалять или перезаписывать чужой ярлык: линия 1.x трогает только ярлыки, ведущие в `%LOCALAPPDATA%\ZapretControl1`, линия 2.x только в `%LOCALAPPDATA%\ZapretControl`.

## Сборка и релиз

- Линия 1.x: основная версия `1.10.4` задаётся в `src\Zapret.App\Zapret.App.csproj` и дублируется в `src\Zapret.Core\UpdateService.cs` (`AppInfo.Version`) и `src\Zapret.Setup\Zapret.Setup.csproj`. Движок и upstream: zapret 1.10.4. Номер сборки оболочки хранится в `AppInfo.Build` и добавляется четвёртым числом: `1.10.4.1`.
- Линия 2.x: основная версия `2.0.0` в тех же трёх местах, номер сборки в `AppInfo.Build`: `2.0.0.1`. Движок и upstream: zapret 2.0.0.
- Самообновление оболочки читает релизы `anteaterantibus-tech/GUI_for_Zapret` (`AppInfo.SelfRepo`). Тег релиза содержит полную версию с номером сборки, например `v2.0.0.1`, ассет для замены: `ZapretControl-<версия>-Portable.exe`.
- Линия 1.x собирается в `release\1.x\`, линия 2.x в `release\`. У каждой линии свой `backup\`.
- Линия 1.x принимает только обновления движка с major 1, линия 2.x только с major 2 и выше. Проверка в `UpdateService` (`AppInfo.EngineMajor`), обход её не допускается.
- Службы: `zapret1` для линии 1.x, `zapret` для линии 2.x. Данные: `%APPDATA%\ZapretControl1` и `%APPDATA%\ZapretControl`. Установка: `%LOCALAPPDATA%\ZapretControl1` и `%LOCALAPPDATA%\ZapretControl`.
- Портативный exe именуется с версией и словом Portable: `ZapretControl-<версия>-Portable.exe`. Вариант `-fx` больше не собирается.
- Обычная сборка для установщика: `dist\ZapretControl-<версия>.exe`, без слова Portable в заголовке.
- Установщик: `ZapretControl-<версия>-Setup.exe`; архив: `ZapretControl-<версия>.zip`.
- Очистка: `tools\cleanup-release.ps1` с нужным `-ReleaseDir`, вызывается из `make-portable.ps1`, `make-release.ps1` и `make-setup.ps1`.
- Перед релизом прогнать проверки: `dotnet run --project src\Zapret.Check -c Release -- src\zapret`.
- Приложение поддерживает оба движка: Zapret 1.x (`bin\winws.exe`) и Zapret 2.0 (`bin\winws2.exe`, папка `lua`). Движок определяется по содержимому папки, ломать поддержку 1.x нельзя.
- Команды сборки линии 2.x: `tools\make-portable.ps1`, затем `tools\make-release.ps1`, затем `tools\make-setup.ps1`.

## Списки

- Файлы `lists\*-user.txt` принадлежат пользователю, приложение их не перезаписывает.
- Базовые списки при обновлении объединяются, ручные правки сохраняются.
- Перед массовыми изменениями списков делать резервную копию папки `lists`.
- «Не обходить YouTube» по умолчанию выключено: YouTube под обходом, пока пользователь сам не нажмёт кнопку.
