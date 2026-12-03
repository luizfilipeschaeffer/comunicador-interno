---
name: Escolher pasta instalação
overview: Adicionar no assistente um passo para escolher a pasta de cada componente (Client, Admin, Admin Simples), persistir o caminho no registry e fazer install/update/uninstall/self-install lerem esse destino em vez dos paths hardcoded.
todos:
  - id: resolve-paths
    content: Tornar InstallDir do Client e UserInstallDir do Admin/AdminSimple resolvíveis via registry + override; API Mark/Resolve
    status: completed
  - id: client-cli-flag
    content: Adicionar --install-dir no ClientCli e limpar path antigo em reinstall com destino novo
    status: completed
  - id: installer-ui
    content: Novo passo InstallLocation na MainWindow com TextBox+Browse por componente
    status: completed
  - id: engine-wire
    content: Passar destinos no InstallEngine, QuietUpdateRunner e uninstall
    status: completed
isProject: false
---

# Escolher pasta de instalação

## Situação atual

Os destinos estão fixos e a UI só escolhe **quais** componentes instalar:

- Client → `%ProgramData%\ComunicadorInterno\Client` ([InstallEngine.cs](src/ComunicadorInterno.Installer/InstallEngine.cs), [ClientServiceConstants.cs](src/ComunicadorInterno.Client/ClientServiceConstants.cs))
- Admin → `%LocalAppData%\ComunicadorInterno\Admin`
- Admin Simples → `%LocalAppData%\ComunicadorInterno\AdminSimple` via [AppSelfInstall.UserInstallDir](src/ComunicadorInterno.Shared/AppSelfInstall.cs)

O Client já grava `HKLM\SOFTWARE\ComunicadorInterno\Client\InstallPath`, mas **não lê** esse valor para decidir o destino — só espelha o path fixo.

## Abordagem

Uma pasta **por componente selecionado** (defaults iguais aos de hoje). Prefill com o path já instalado se existir. Update silencioso e uninstall passam a resolver o destino pelo registry.

```mermaid
flowchart LR
  UI[Passo Local] --> Eng[InstallEngine]
  Eng -->|--install-dir| ClientCli[Client --install]
  Eng -->|destDir| AdminCopy[Copia Admin/AdminSimple]
  ClientCli --> RegHKLM[HKLM InstallPath]
  AdminCopy --> RegHKCU[HKCU InstallPath]
  Quiet[QuietUpdateRunner] --> RegHKLM
  Quiet --> RegHKCU
```

## 1. Resolução de paths (núcleo)

**Client** em [ClientServiceConstants.cs](src/ComunicadorInterno.Client/ClientServiceConstants.cs):

- `DefaultInstallDir` = path atual (ProgramData)
- `InstallDir` = override de processo → diretório de `InstallPath` no HKLM → default
- API `SetInstallDirOverride(dir)` usada no início do `--install`
- `MarkInstalled` / PATH / ACL / identity continuam derivados de `InstallDir`

**CLI** em [ClientCli.cs](src/ComunicadorInterno.Client/ClientCli.cs):

- Aceitar `--install-dir "C:\...\Client"`
- Em reinstall com path diferente: limpar o path **antigo** (lido do registry) antes de aplicar o override novo

**Admin / Admin Simples** em [AppSelfInstall.cs](src/ComunicadorInterno.Shared/AppSelfInstall.cs) (ou helper mínimo ao lado):

- `ResolveUserInstallDir(appFolder)` = HKCU `SOFTWARE\ComunicadorInterno\{folder}\InstallPath` → default `UserInstallDir`
- `MarkUserInstalled(appFolder, exePath)` grava o exe path
- Usar isso em install, update, uninstall e no `Ensure` de [Admin/App.xaml.cs](src/ComunicadorInterno.Admin/App.xaml.cs) / [AdminSimple/App.xaml.cs](src/ComunicadorInterno.AdminSimple/App.xaml.cs)

## 2. UI do instalador

Em [MainWindow.xaml](src/ComunicadorInterno.Installer/MainWindow.xaml) + [MainWindow.xaml.cs](src/ComunicadorInterno.Installer/MainWindow.xaml.cs):

- Novo passo `InstallLocation` **depois de Products** (antes de AdminToken / ClientConfig)
- Para cada checkbox marcado: TextBox + botão “Procurar…” (`OpenFolderDialog`)
- Defaults pré-preenchidos; se já instalado, usar path resolvido do registry
- Validar pasta não vazia e gravável o bastante (existência ou criação)
- Fluxo Voltar/Avançar inclui o novo passo

## 3. InstallEngine + quiet update + uninstall

[InstallEngine.cs](src/ComunicadorInterno.Installer/InstallEngine.cs):

- `InstallDir` / `InstalledClientExePath` passam a resolver via registry (mesmo critério do Client)
- `RunClientInstallAsync` acrescenta `--install-dir "..."` 
- `InstallDesktopApp` recebe `destDir` explícito, copia, atalho e `MarkUserInstalled`
- `IsAdminInstalled` / `IsAdminSimpleInstalled` / uninstall usam `ResolveUserInstallDir`

[QuietUpdateRunner.cs](src/ComunicadorInterno.Installer/QuietUpdateRunner.cs):

- Atualizar binários no path resolvido (não no default fixo)

## 4. Fora de escopo (de propósito)

- Cache do próprio `Install.exe` (`ProgramData\...\Installer`) continua fixo
- `install.ps1` legado: só alinhar se ainda for caminho ativo; o fluxo oficial é o `Install.exe`
- Sem migração fancy de dados entre pastas: reinstall no novo path limpa o antigo (Client) / remove pasta antiga (Admin)

## Check

Após implementar: smoke mental/assert de que `Resolve` com registry setado ≠ default, e que `--install-dir` altera `InstallDir` antes do `MarkInstalled`.
