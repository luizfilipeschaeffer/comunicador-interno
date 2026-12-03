---
name: Calls identity and busy
overview: Corrigir automaticamente (1) o mesmo PersonId em duas máquinas (Client/Admin errados recebendo a mesma chamada) e (2) chamadas concorrentes sem lock, com supersede no servidor e dismiss nos overlays Admin.
todos:
  - id: identity-server
    content: "Join+PresenceTracker: validar MAC, mapear connection→MAC, kick MAC diferente no mesmo PersonId"
    status: completed
  - id: identity-client
    content: EnsureHardwareIdentity sempre MAC; HubClient passa machineId; ServicePresenceLoop auto-rebind
    status: completed
  - id: busy-sendcall
    content: SendCall supersede roots abertos do ToPersonId; status superseded
    status: completed
  - id: busy-escalate
    content: EscalateIfUnansweredAsync pula gestores busy
    status: completed
  - id: admin-dismiss
    content: "Admin + AdminSimple: CallDismissed + CallAlertPresenter.Dismiss"
    status: completed
  - id: self-check
    content: Self-check mínimo MAC match + busy query
    status: completed
isProject: false
---

# Identidade cruzada + busy de chamada

## Problema

Dois buracos distintos geram “Client e Admin sendo chamados ao mesmo tempo”:

1. **Identidade** — `Join(personId)` aceita qualquer conexão sem MAC; `ServicePresenceLoop` faz Join cego com `PersonId` stale. Duas máquinas no grupo `person:{id}` → mesmo `IncomingCall` (caso Guinther).
2. **Concorrência** — `SendCall` sempre cria call nova; escalação empilha gestores busy; Admin/AdminSimple **não** tratam `CallDismissed` → overlays zumbis.

```mermaid
flowchart LR
  subgraph identityBug [Identidade]
    A[PC Bernardinho Join pid=Guinther] --> G[person:Guinther]
    B[PC Guinther Join pid=Guinther] --> G
    G --> Both[IncomingCall nos dois]
  end
  subgraph busyBug [Busy]
    S1[SendCall 1] --> O1[overlay Y]
    S2[SendCall 2] --> O2[overlay Y empilhado]
    Esc[escalacao 15s] --> Mgr[gestor sem dismiss]
  end
```

## Parte 1 — Identidade (detectar + auto-corrigir)

**Regra:** várias conexões no mesmo `PersonId` só são válidas se tiverem o **mesmo MAC** (serviço + agente no mesmo PC). MAC diferente = máquina errada → kick + forçar rebind.

### Servidor

- Estender [`CallsHub.Join`](src/ComunicadorInterno.Server/Hubs/CallsHub.cs) para receber `machineId` (assinatura nova; manter overload/compat no `HubClient` como já faz com `available`).
- Validar: `RawMacFromMachineId(machineId)` deve bater com `person.MacAddress` / raw de `person.MachineId`. Se não bater → `HubException` (cliente cai no fluxo FindByMachine/Register).
- Em [`PresenceTracker`](src/ComunicadorInterno.Server/Services/PresenceTracker.cs): guardar `connectionId → rawMac` no `SetOnline`.
- No `Join`/`Register` bem-sucedido: **abortar** conexões do mesmo `personId` cujo MAC ≠ MAC atual (expulsa o PC “emprestado”; mantém serviço+agente do MAC certo).

### Clientes

- [`LocalStore.EnsureHardwareIdentity`](src/ComunicadorInterno.Shared/LocalStore.cs): **sempre** sobrescrever `MachineId` com MAC atual (hoje só escreve se inválido — MAC copiado de imagem fica congelado).
- [`HubClient.JoinAsync`](src/ComunicadorInterno.Shared/HubClient.cs): passar `machineId` local; fallbacks para servidores antigos sem o parâmetro.
- [`ServicePresenceLoop`](src/ComunicadorInterno.Client/ServicePresenceLoop.cs): antes do Join, se `PersonId` setado mas MAC local ≠ identity / Join rejeitado → limpar `PersonId`, `FindByMachine`/`Register`, salvar identity. Auto-heal sem intervenção manual.

## Parte 2 — Busy / uma call ativa por destinatário

**Regra:** pessoa busy ⇔ existe `Call` com `ToPersonId == id && SeenAt == null`. Segundo envio **supersede** (não reject).

### Servidor — [`CallsHub.SendCall`](src/ComunicadorInterno.Server/Hubs/CallsHub.cs)

Antes do `Add` da call nova:

1. Buscar roots abertos: `ToPersonId == to.Id && ParentCallId == null && SeenAt == null`.
2. Para cada um: `CancelEscalation`, marcar root + filhos com `SeenAt`, `DismissCallTreeAsync`, notificar remetente antigo com status `"superseded"`.
3. Criar e entregar a call nova como hoje.

### Escalação — `EscalateIfUnansweredAsync`

- Antes de criar child para gestor: se gestor já busy → **skip**.
- Se nenhum child criado → `"unanswered"` (mesmo caminho de hoje sem gestores online).

### Admin / AdminSimple (necessário para o dismiss do servidor funcionar)

Espelhar o Client:

- `CallAlertPresenter.Dismiss(callId)` + dicionário de dismissers (como em [`Client/CallAlertPresenter.cs`](src/ComunicadorInterno.Client/CallAlertPresenter.cs)).
- `MainWindow`: `_hub.CallDismissed += OnCallDismissed` → `Dismiss(callId)`.

Arquivos: [`Admin/CallAlertPresenter.cs`](src/ComunicadorInterno.Admin/CallAlertPresenter.cs), [`Admin/MainWindow.xaml.cs`](src/ComunicadorInterno.Admin/MainWindow.xaml.cs), equivalentes em AdminSimple.

## Fora de escopo

- Fila de chamadas.
- Busy ligado a lock de sessão / `IsAvailable`.
- Mudança do timer de escalação (15s).

## Check mínimo

Um self-check/assert pequeno: helper de “MAC bate” + query “busy = SeenAt null” (padrão ponytail, sem framework de teste).
