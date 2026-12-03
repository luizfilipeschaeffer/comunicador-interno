---
name: Validar update agente
overview: Validar se o Client (agente) instalado nesta máquina está na versão do release; se estiver desatualizado, atualizar in-place no caminho já registrado. Customizar pasta fica só para reinstalação manual pelo Install.exe depois.
todos:
  - id: locate-agent
    content: Ler InstallPath HKLM + versão do Client instalado e estado do processo --agent
    status: completed
  - id: compare-release
    content: Comparar com GET /api/releases/client (versão/SHA) e self-check NeedsUpdate se aplicável
    status: completed
  - id: update-inplace
    content: "Se desatualizado: --check-update / quiet update sem mudar pasta"
    status: completed
  - id: confirm-post
    content: Confirmar mesmo InstallPath, versão alinhada e agente de volta
    status: completed
  - id: note-custom-reinstall
    content: Confirmar que reinstall manual com pasta custom continua disponível (sem executar nesta rodada)
    status: completed
isProject: false
---

# Validar e atualizar o agente in-place

## Escopo (fechado)

- **Alvo:** só o **Client/agente** (`ComunicadorInterno.Client.exe`).
- **Regra:** se desatualizado → quiet update **no mesmo** `InstallDir` (HKLM → ProgramData).
- **Fora deste passo:** mudar pasta agora. Reinstalação com pasta customizada continua disponível depois, via UI do [`Install.exe`](src/ComunicadorInterno.Installer/MainWindow.xaml.cs) (passo Local de instalação).

## Por que in-place já é o comportamento certo

O quiet update já resolve o destino pelo registry, não pelo default hardcoded:

- Client: [`InstallEngine.InstallDir`](src/ComunicadorInterno.Installer/InstallEngine.cs) → `TryReadClientInstallDirFromRegistry()` ?? ProgramData
- Disparo: [`SilentInstallUpdate.TryStart("client")`](src/ComunicadorInterno.Shared/SilentInstallUpdate.cs) → `Install.exe --quiet --update --app client --local`
- Aplicação: [`QuietUpdateRunner.UpdateClientIfNeeded`](src/ComunicadorInterno.Installer/QuietUpdateRunner.cs) copia para `InstalledClientExePath`, relaunch `--agent`

```mermaid
flowchart LR
  check["Client --check-update"] --> release["GET /api/releases/client"]
  release -->|NeedsUpdate| tryStart["SilentInstallUpdate.TryStart"]
  tryStart --> quiet["Install.exe --quiet --update --app client"]
  quiet --> registry["InstallDir do HKLM"]
  registry --> copy["Copy payload + relaunch --agent"]
```

## Sobre a pergunta 2 (método)

Tradução: **quem roda os testes?** Default deste plano: **eu executo nesta máquina** depois que você aprovar (ler registry/versão, chamar API de release, disparar update se preciso e confirmar pós-update). Você só entra se share/server estiverem inacessíveis daqui.

## Passos de validação (execução)

1. **Localizar instalação atual**
   - HKLM `SOFTWARE\ComunicadorInterno\Client` → `InstallPath`
   - Confirmar `FileVersion` / existência do exe e se o processo `--agent` está vivo

2. **Comparar com o release**
   - `GET http://192.168.60.162:5050/api/releases/client` (ou URL em identity/env)
   - Gate já existente: versão + SHA via [`ReleaseUpdate.LocalNeedsUpdate`](src/ComunicadorInterno.Shared/ReleaseUpdate.cs) / [`FileSha256.NeedsUpdate`](src/ComunicadorInterno.Shared/FileSha256.cs)
   - Self-check rápido: `dotnet run --project tools/NeedsUpdateSelfCheck` se o projeto estiver íntegro

3. **Se desatualizado → atualizar in-place**
   - Preferir o caminho canônico: exe instalado com `--check-update` (respeita gate)
   - Fallback: `Install.exe --quiet --update --app client --local` (share ou `%ProgramData%\ComunicadorInterno\Installer\Install.exe`)
   - **Não** passar `--install-dir` novo — destino = path já registrado

4. **Confirmar pós-update**
   - Mesmo `InstallPath` no registry (não migrou para outra pasta)
   - Versão/SHA do exe alinhados ao release
   - Agente de volta (`--agent` / tarefa / presença)
   - Idempotência: segundo `--check-update` não precisa matar/relaunch se payload igual

5. **Reinstall custom (só documentar / smoke leve)**
   - Confirmar que a UI ainda oferece o passo de pasta e que um reinstall futuro com destino diferente limpa o antigo (já implementado em `InstallEngine` + `AppSelfInstall.RemoveStaleDefaultInstall`)
   - Não executar reinstall custom nesta rodada, a menos que o update in-place falhe por path quebrado

## Critérios de sucesso

- Agente na versão do `GET /api/releases/client`
- `InstallPath` inalterado após o update
- Processo agente operacional
- Sem exigir mudança de pasta; custom path permanece opção manual no instalador

## Se algo falhar

Corrigir só o bug bloqueante no caminho quiet/registry (menor diff). Não redesenhar o pipeline de publish/force/Admin nesta validação.
