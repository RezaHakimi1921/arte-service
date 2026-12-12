# راهنمای agent برای Arte Service

## Git / PR / Deploy

- همهٔ کار معنادار از **Pull Request** می‌رود.
- **Deploy production را agent انجام ندهد**؛ مالک بعد از merge از Git روی سرور deploy می‌کند.
- بدون دستور صریح مالک: نه SSH/SCP به production، نه rebuild stack روی سرور.

جزئیات: `.cursor/rules/pr-git-deploy.mdc`
