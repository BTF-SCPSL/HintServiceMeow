# HintServiceMeow 6.0.0 Beta 1 для EXILED 10.0.0-beta1

Неофициальная адаптация под SCP:SL 15.0 Public Beta. Ветка содержит проект с библиотеками для компиляции. Исходный README относится к оригинальной версии.

## Установка

1. Остановите сервер, сохраните старую DLL и конфигурацию вне каталогов загрузки.
2. Поместите только HintServiceMeow.dll в EXILED/Plugins. Уберите дубликаты HSM, включая варианты с суффиксами Exiled и LabAPI. Оставьте штатные зависимости EXILED 10. Папку Dependencies из архива на сервер копировать не нужно.
3. После запуска проверьте включение HintServiceMeow в журнале и вывод подсказки игроку после WaitingForPlayers. Зависимые плагины, собранные под старые типы Assembly-CSharp, могут потребовать отдельной пересборки.

## Сборка

В корне распакованного проекта выполните с .NET SDK 8 (проверено с 8.0.408) и доступом к NuGet для эталонных сборок .NET Framework 4.8

    dotnet build HintServiceMeow/HintServiceMeow.csproj -c ExiledPublish -p:Platform=x64

Результат находится в bin/ExiledPublish/HintServiceMeow.dll. Внутреннее имя и версия сохранены как в оригинальном EXILED-релизе. Для EXILED используйте конфигурацию ExiledPublish.

## Изменения и источники

- https://github.com/MeowServer/HintServiceMeow/releases/tag/V6.0.0-Beta.1 — исходный код. Исправлены ссылки ReferenceHub и MEC, импорт InventorySystem.Items для ItemType и ItemCategory, проверка версии EXILED. В PlayerDisplay устранён CS1998, обработчик очереди возвращает Task<bool> без вложенной задачи.
- https://github.com/ExMod-Team/EXILED/releases/tag/v10.0.0-beta1 — Exiled.API, Exiled.Events и 0Harmony из Exiled.tar.gz.
- https://exmod-team.github.io/SL-References/Dev.zip — остальные библиотеки из набора, используемого в release.yml EXILED. Снимок Dev.zip имеет SHA-256 ce3e8b7698efbc93cf540d537dddb6817bc1cc103a0bd466b6ed6672edb06970. Хеши отдельных DLL приведены в Dependencies.sha256.

Проверка через отражение на .NET 8 охватывает загрузку типов, поле CommonHint и наличие методов, используемых Harmony. Игровой сервер и клиент не запускались. Версии игровых библиотек взяты из SL-References, совпадение с конкретной установкой сервера не проверялось.
