# Документация сервиса входа

Сервис входа и доступа для ваших приложений: люди входят по телефону, почте или коду, у каждого приложения свои роли и
права, а вы подключаете его как готовый компонент, не пишете вход заново.

## С чего начать

| Я хочу… | Читать |
|---|---|
| понять, что это и что умеет | [overview.md](overview.md) |
| запустить у себя и попробовать | [getting-started.md](getting-started.md) |
| подключить к своему проекту | [embedding-guide.md](embedding-guide.md) |
| настроить способы входа и коды | [login-methods.md](login-methods.md) |
| управлять ролями, правами и доступом | [access-and-roles.md](access-and-roles.md) |
| личный кабинет и оформление под проект | [account-and-branding.md](account-and-branding.md) |
| перенести пользователей из старого сервиса | [migrating-users.md](migrating-users.md) |

## Развёртывание и эксплуатация

| Тема | Документ |
|---|---|
| что смотреть, что делать по оповещениям, сколько держит сервис, чек-листы «перед боем» и «после выката» | [operations.md](operations.md) |
| выпустить версию и поставить её (Compose, Kubernetes) | [release.md](release.md) |
| окружения и что где хранится | [environments.md](environments.md) |
| секреты | [secrets.md](secrets.md) |
| метрики и дашборд | [monitoring.md](monitoring.md) |
| сколько входов в секунду держит сервис, что упирается первым | [load-testing.md](load-testing.md) |
| миграции базы и настроек проектов | [migrations.md](migrations.md) |
| Kubernetes (Helm-чарт) | [kubernetes.md](kubernetes.md) |

## Для разработчиков сервиса

Почему всё устроено так, ловушки и планы — в [технической документации](tech/README.md). Пользователю сервиса она не
нужна.
