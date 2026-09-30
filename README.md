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
COMUNICADOR_ADVERTISE_URL=http://192.168.60.60:5050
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

Firewall do Linux: liberar a porta TCP e `5051/udp`.

Localmente (fora do Portainer), um arquivo `.env` na pasta do compose continua funcionando (o Compose lê sozinho para `${VAR}`).

Admin/Client nos PCs Windows descobrem o servidor sozinhos; não precisa de relay.

### Build da imagem (se não usar build no Portainer)

```bash
docker build -t comunicador-interno-server:latest .
```

## Dev local no Windows (Docker Desktop)

Broadcast UDP da bridge do Desktop **não** chega na LAN. Use o compose de dev + relay no host:

```powershell
$env:COMUNICADOR_ADVERTISE_URL = "http://192.168.60.60:5050"
docker compose -f docker-compose.windows-dev.yml up -d --build
.\start-server.ps1
```

## Apps Windows

Pasta final:

```
ComunicadorInterno/
  Admin/ComunicadorInterno.Admin.exe    (arquivo único)
  Client/ComunicadorInterno.Client.exe  (arquivo único)
```

```powershell
.\publish.ps1
```

**Admin** e **Cliente** são `PublishSingleFile` + self-contained: basta copiar o `.exe`; na execução o runtime extrai o restante. Não precisa instalar .NET.

### Primeira execução

- **Admin:** nome completo; setor **ADM**.
- **Cliente:** nome completo + setor (**Suporte** ou **Desenvolvimento**).

Ambos sobem minimizados na bandeja e iniciam com o Windows.

### Uso

1. Colaboradores se identificam no Cliente → aparecem nos cards do Admin.
2. Admin clica no card → escolhe mensagem → envia.
3. Destinatário vê tela cheia e confirma “Recebido”.

## Nuvem (depois)

URL manual em `%AppData%\ComunicadorInterno\<Admin|Client>\identity.json` (`ManualServerUrl`).
