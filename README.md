# Comunicador Interno

Chamadas em tempo real na LAN (Windows): o **Admin** (dono/diretor) dispara mensagens unidirecionais; o **Cliente** recebe em tela cheia.

## Componentes

| Peça | Descrição |
|------|-----------|
| `ComunicadorInterno.Server` | API + SignalR + discovery UDP — **Docker/Portainer (Linux)** |
| `ComunicadorInterno.Admin` | App Windows do grupo **ADM** |
| `ComunicadorInterno.Client` | App Windows do colaborador (**só recebe**) |

## Servidor em produção (Portainer / Linux)

Use `network_mode: host` para o beacon UDP anunciar o servidor na LAN.

1. No Portainer → Stacks → Environment variables, defina (ou use `.env.example` como referência):

```env
COMUNICADOR_ADVERTISE_URL=http://192.168.60.162:5050
ASPNETCORE_URLS=http://0.0.0.0:5050
COMUNICADOR_DISPLAY_NAME=Comunicador Interno
COMUNICADOR_INSTANCE_ID=comunicador-1
```

Não é necessário arquivo `.env` dentro do Portainer — as variáveis da stack bastam.

2. Cole/use o `docker-compose.yml` e faça Deploy.
3. Atualizar a stack (Git): **desmarque** “Pull latest image versions” / “Re-pull image”.
   A imagem é **build local** (`build: .` + `pull_policy: build`) — não existe no Docker Hub.
4. Portas típicas:
   - **TCP** (conforme `ASPNETCORE_URLS`, ex. 5050) — HTTP + SignalR
   - **UDP 5051** — discovery
   - **TCP 5052** — `sqlite-web` (consultar o `comunicador.db` no browser)

Firewall do Linux: liberar a porta TCP do Server, `5051/udp` e, se for usar a UI do banco, `5052/tcp`.

### Consultar o banco no browser (`sqlite-web`)

A stack sobe um sidecar **coleifer/sqlite-web** no **mesmo volume** `/data` (somente leitura):

| Ambiente | URL |
|----------|-----|
| **Produção (Portainer)** | `http://IP_DO_SERVIDOR:5052` — este é o DB real |
| Dev local (Docker Desktop) | http://127.0.0.1:5052 — só o `./data` local (stub) |

Sem autenticação — use só na LAN/VPN, ou feche a porta 5052 no firewall quando não precisar. Porta: `SQLITE_WEB_PORT` (default `5052`).

```powershell
.\start-sqlite-web.ps1 -ProdHint   # imprime URL do Server de produção
.\start-sqlite-web.ps1             # sobe UI no DB local de dev
```

**Não apague** linhas no sqlite-web. No Admin use **Remover pessoa** (`IsActive=false`).

### Identidade de máquina (MAC Npcap / loopback)

O MAC `02:00:4C:4F:4F:50` (Npcpcap/Loopback) é **igual em vários PCs** e já misturou identidades (ex. Guinther ↔ outro host).

1. Deploy **Server** + **Client** + **Admin** com o `HardwareId` que ignora loopback/Npcpcap e grava `MachineGuid`.
2. Reinicie o serviço Client / abra o Admin nos PCs afetados — rebind automático (heal por hostname/guid).
3. Se restar card zumbi com MAC `02004C4F4F50` e hostname errado: no Admin, **Remover pessoa** (não DELETE no SQL).
4. Confira logs: `%ProgramData%\ComunicadorInterno\Logs\` e `GET /api/people` (MACs distintos por hostname).

Localmente (fora do Portainer), um arquivo `.env` na pasta do compose continua funcionando (o Compose lê sozinho para `${VAR}`).

Admin/Client nos PCs Windows descobrem o servidor sozinhos; não precisa de relay.

### Build da imagem (se não usar build no Portainer)

```bash
docker build -t comunicador-interno-server:latest .
```

## Dev local no Windows (Docker Desktop)

Broadcast UDP da bridge do Desktop **não** chega na LAN. Use o compose de dev + relay no host:

```powershell
$env:COMUNICADOR_ADVERTISE_URL = "http://192.168.60.162:5050"
docker compose -f docker-compose.windows-dev.yml up -d --build
.\start-server.ps1
```

## Apps Windows

Pasta final:

```
ComunicadorInterno/
  Admin/ComunicadorInterno.Admin.exe    (arquivo único)
  Client/ComunicadorInterno.Client.exe  (arquivo único — instalar como serviço)
```

```powershell
.\publish.ps1
```

**Admin** e **Cliente** são `PublishSingleFile` + self-contained: basta copiar o `.exe`; na execução o runtime extrai o restante. Não precisa instalar .NET.

### Cliente = serviço Windows (sem bandeja / sem “Programas e Recursos”)

O Cliente **não** é app de bandeja. Instale como serviço (Administrador + **segredo do dia**). O serviço sobe um agente oculto na sessão do usuário e **relança** se alguém matar o processo.

**Segredo do dia** (install/start/status/repair) = `dia × mês × ano` (data local).  
Ex.: 30/09/2026 → `30 × 9 × 2026 = 547020`.

**Token de stop/uninstall** = `dia × mês × ano × 22`.  
Ex.: 30/09/2026 → `547020 × 22 = 12034440`.

```powershell
# Instalar (nome + setor obrigatórios → zero interação depois)
.\ComunicadorInterno.Client.exe --install --key 547020 --name "Fulano da Silva" --sector Suporte

# Operação
.\ComunicadorInterno.Client.exe --status --key 547020
.\ComunicadorInterno.Client.exe --start --key 547020
.\ComunicadorInterno.Client.exe --stop --token 12034440
.\ComunicadorInterno.Client.exe --uninstall --token 12034440
```

- Arquivos em `C:\ProgramData\ComunicadorInterno\Client\`
- Serviço `ComunicadorInternoClient` (start automático no boot) + tarefa de logon (qualquer usuário)
- Após instalar com `--name`/`--sector`, **não pede nada ao usuário**: conecta sozinho e recebe avisos
- Parar/remover: **somente** CLI com token `dia × mês × ano × 22` (Administrador)

### Admin — primeira execução

- Nome completo; setor **ADM**; inicia com o Windows (bandeja).

### Uso

1. Cliente instalado como serviço → colaborador aparece nos cards do Admin.
2. Admin clica no card → escolhe mensagem → envia.
3. Destinatário vê o alerta (todos os monitores) e responde pelos botões.

## Nuvem (depois)

URL manual em `%AppData%\ComunicadorInterno\<Admin|Client>\identity.json` (`ManualServerUrl`).
