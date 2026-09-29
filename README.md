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

1. Copie e edite o `.env`:

```bash
cp .env.example .env
# edite COMUNICADOR_ADVERTISE_URL e ASPNETCORE_URLS
```

Exemplo `.env`:

```env
COMUNICADOR_ADVERTISE_URL=http://192.168.60.60:5050
ASPNETCORE_URLS=http://0.0.0.0:5050
COMUNICADOR_DISPLAY_NAME=Comunicador Interno
COMUNICADOR_INSTANCE_ID=comunicador-1
```

2. No Portainer → Stacks: use o `docker-compose.yml` + o `.env` (ou cole as mesmas variáveis em Environment).
3. Deploy. Portas típicas:
   - **TCP** (conforme `ASPNETCORE_URLS`, ex. 5050) — HTTP + SignalR
   - **UDP 5051** — discovery

Firewall do Linux: liberar a porta TCP do `.env` e `5051/udp`.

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
  Admin/ComunicadorInterno.Admin.exe
  Client/ComunicadorInterno.Client.exe
```

```powershell
.\publish.ps1
```

Requer [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).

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
