# PST Exporter

CLI non interattiva per esportare **una casella per processo** in PST Unicode,
su Linux headless, Windows e macOS, **senza Outlook**.
Supporta Gmail API, Microsoft Graph e IMAP generico su TLS.
Include batch CSV parallelo, progresso periodico, retry e checkpoint verificati.

Il progetto utilizza **C# e .NET 10 LTS** con Aspose.Email per la scrittura PST.
**Serve una licenza Aspose.Email per .NET**: l'esportazione reale non utilizza
mai la modalità di valutazione.

## Installazione e distribuzione

### Prerequisiti e scelta della distribuzione

Per compilare dai sorgenti servono **Git**, accesso a NuGet e
l'[SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0), non soltanto
il runtime. Non servono Visual Studio, Outlook o un ambiente grafico.
`global.json` richiede **10.0.404 o un SDK stabile successivo della linea 10.0**:
un SDK 10.0.1xx/10.0.3xx precedente non basta; la sola installazione di .NET 11
non soddisfa questa configurazione. Non abbassare la versione in `global.json`
per aggirare un SDK mancante.

Per usare una directory **già pubblicata self-contained per il proprio sistema
e CPU**, SDK e runtime .NET non sono necessari: conservare tutti i suoi file
e avviare l'eseguibile come indicato sotto. Le directory `artifacts/...` vengono
create da `dotnet publish`, non sono incluse nel clone Git. Non confondere un
download dei sorgenti con un pacchetto eseguibile.

| Sistema/CPU | RID da pubblicare | Eseguibile |
| --- | --- | --- |
| Windows Intel/AMD 64 bit | `win-x64` | `pst-exporter.exe` |
| Linux Intel/AMD 64 bit | `linux-x64` | `pst-exporter` |
| Linux ARM64 | `linux-arm64` | `pst-exporter` |
| macOS Apple Silicon | `osx-arm64` | `pst-exporter` |
| macOS Intel | `osx-x64` | `pst-exporter` |

Questi sono i RID configurati, non una dichiarazione di qualificazione di tutti
i backend nativi. Windows ARM64 nativo e Linux musl/Alpine non sono configurati;
vedere [verifiche e limiti](#verifiche-e-limiti-della-qualificazione).
Usare versioni del sistema operativo ancora supportate da
[.NET su Windows](https://learn.microsoft.com/dotnet/core/install/windows),
[Linux](https://learn.microsoft.com/dotnet/core/install/linux) o
[macOS](https://learn.microsoft.com/dotnet/core/install/macos).

### Windows: installazione SDK e comando `dotnet` non trovato

I comandi Windows di questa guida sono per **PowerShell a 64 bit**, non per
Bash o `cmd.exe`. Installare SDK e Git, accettando l'eventuale richiesta UAC:

```powershell
winget install --id Microsoft.DotNet.SDK.10 --exact --source winget
winget install --id Git.Git --exact --source winget
```

**Chiudere completamente Windows Terminal/PowerShell e riaprirlo dal menu
Start**, non soltanto aprire un'altra scheda. Riavviare anche VS Code se si usa
il suo terminale: i processi già aperti possono conservare il vecchio `PATH`.
Poi verificare:

```powershell
dotnet --info
dotnet --list-sdks
git --version
```

Se `dotnet` non viene riconosciuto, distinguere installazione e `PATH`:

```powershell
winget list --id Microsoft.DotNet.SDK.10 --exact
where.exe dotnet
Test-Path "$env:ProgramFiles\dotnet\dotnet.exe"
```

Se `Test-Path` restituisce `True`, provare il percorso completo e rendere il
comando disponibile **nella console corrente**:

```powershell
& "$env:ProgramFiles\dotnet\dotnet.exe" --info
$env:Path = "$env:ProgramFiles\dotnet;$env:Path"
dotnet --list-sdks
```

Per la correzione permanente aprire dal menu Start **Modifica le variabili
d'ambiente per l'account**, modificare `Path` e aggiungere una nuova voce
`C:\Program Files\dotnet` (o il percorso reale verificato), **senza sostituire
le altre voci**. Chiudere e riaprire completamente il terminale. Impostare solo
`DOTNET_ROOT` non rende `dotnet` disponibile come comando; evitare `setx PATH`
con l'intero valore corrente, che può duplicare o troncare il `PATH`.

Se il file non esiste, controllare anche `C:\Program Files\dotnet\x64\dotnet.exe`
su Windows ARM con SDK x64, oppure `C:\Program Files (x86)\dotnet\dotnet.exe`
per un'installazione x86. Non aggiungere un percorso inesistente al `PATH` e
non privilegiare l'SDK x86 per questa distribuzione x64. Se winget segnala
l'installazione ma manca l'eseguibile, scaricare l'installer **SDK 10 x64**
dalla pagina Microsoft e usare la riparazione/reinstallazione; riaprire poi
il terminale. Su Windows ARM usare la documentazione Microsoft sui percorsi
per architettura; la distribuzione nativa ARM64 dell'app non è qualificata.

Se `dotnet` funziona ma nel repository appare **A compatible .NET SDK was not
found**, controllare `dotnet --list-sdks` e aggiornare la linea 10:

```powershell
winget upgrade --id Microsoft.DotNet.SDK.10 --exact --source winget
```

Se winget non offre un SDK sufficientemente recente, usare l'installer SDK 10
aggiornato sul sito Microsoft. Non basta vedere un runtime 10 in
`dotnet --list-runtimes`.

### Linux: installazione SDK e dipendenze native

Su **Ubuntu 24.04/26.04**, con i repository Ubuntu aggiornati:

```bash
sudo apt-get update
sudo apt-get install -y dotnet-sdk-10.0 git ca-certificates curl
dotnet --info
dotnet --list-sdks
```

Per altre distribuzioni seguire la
[procedura Microsoft specifica](https://learn.microsoft.com/dotnet/core/install/linux)
e installare Git con il gestore pacchetti del sistema. Non mescolare pacchetti
.NET provenienti da feed diversi. Se il pacchetto manca o l'SDK disponibile
è precedente a 10.0.404, si può installare l'SDK 10 aggiornato nella directory
utente tramite lo [script ufficiale](https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script).
Da una directory di lavoro, con `curl` già disponibile:

```bash
curl -fsSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh
bash ./dotnet-install.sh --channel 10.0 --quality GA --install-dir "$HOME/.dotnet"
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$PATH"
dotnet --info
dotnet --list-sdks
```

Non eseguire lo script con `sudo`: questa è un'installazione utente.
Per renderla disponibile nei terminali successivi aggiungere le due righe
`export` al profilo della propria shell (`~/.bashrc` per Bash interattiva,
`~/.zshrc` per Zsh); nei servizi/cron configurare esplicitamente l'ambiente
o usare il percorso completo. Lo script **non installa le dipendenze native**.

Una pubblicazione self-contained non include OpenSSL o ICU. Utilizzare una
distribuzione supportata con **OpenSSL 3**, ICU, certificati CA, timezone e
librerie di sistema aggiornati; consultare l'elenco delle dipendenze nella
pagina Microsoft della propria distribuzione, anche su macchine senza SDK.
Arch Linux e altre rolling release possono usare l'installazione utente, ma
non vanno considerate automaticamente distribuzioni supportate da Microsoft.
Non installare OpenSSL obsoleto e non abilitare l'invariant globalization per
nascondere un'ICU mancante. Gli override `CLR_OPENSSL_VERSION_OVERRIDE`
incompatibili con OpenSSL 3 vengono rifiutati prima dell'esportazione.

### macOS: installazione SDK e architettura

Scaricare dalla pagina [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0)
il pacchetto **SDK `.pkg`**, Arm64 per Apple Silicon (M1 e successivi) oppure
x64 per Intel, e completare l'installer. Scegliere una versione 10.0.404 o
successiva della linea 10.0, non il solo runtime o l'SDK di un'altra linea.
Per Git, se non è già disponibile, installare i Command Line Tools Apple:

```bash
xcode-select --install
```

Completare la finestra di installazione e aprire un nuovo terminale:

```bash
git --version
uname -m
dotnet --info
dotnet --list-sdks
```

`arm64` identifica Apple Silicon, `x86_64` Intel o una shell sotto Rosetta.
Su Apple Silicon preferire un terminale e un SDK nativi Arm64.
Se `dotnet` non viene trovato dopo l'installer, provare:

```bash
/usr/local/share/dotnet/dotnet --info
export DOTNET_ROOT="/usr/local/share/dotnet"
export PATH="$DOTNET_ROOT:$PATH"
```

Se il percorso esiste, aggiungere le due righe `export` a `~/.zprofile` per
renderle disponibili nelle nuove sessioni Zsh di login. Per installazioni
manuali usare la directory effettiva (ad esempio `$HOME/.dotnet`) e consultare
la [diagnosi Microsoft](https://learn.microsoft.com/dotnet/core/install/macos#troubleshooting)
in presenza di SDK x64 e Arm64 affiancati. Non disabilitare globalmente Gatekeeper
per avviare un pacchetto scaricato: verificarne provenienza e integrità e seguire
le indicazioni macOS per autorizzare soltanto l'app attendibile.

### Recuperare i sorgenti e avviare con l'SDK (tutti i sistemi)

Dopo l'installazione, i seguenti comandi funzionano in PowerShell e Bash/Zsh.
Se il repository è già stato clonato, entrare nella sua directory anziché
clonarlo di nuovo. Eseguire tutti i comandi .NET dalla radice che contiene
`PstExporter.slnx` e `global.json`:

```console
git clone https://github.com/AntonioGuerrisi/PST-Exporter.git
cd PST-Exporter
dotnet --version
dotnet restore PstExporter.slnx --locked-mode
dotnet build PstExporter.slnx -c Release --no-restore
dotnet run --project src/PstExporter -c Release --no-build -- --help
```

Controllare che ogni comando termini correttamente prima del successivo.
`--help` non richiede licenza o credenziali. Per esportare senza pubblicare,
sostituire `--help` con gli argomenti dell'export: il separatore `--` distingue
gli argomenti dell'app da quelli di `dotnet run`. Funziona anche per
`-- batch --csv ... --parallel ...`.

### Pubblicare e avviare l'eseguibile

**Windows x64, PowerShell**, dalla radice del repository:

```powershell
dotnet publish src/PstExporter -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=false -o artifacts/win-x64
.\artifacts\win-x64\pst-exporter.exe --help
```

PowerShell non cerca nella directory corrente: usare `.\pst-exporter.exe`
quando ci si trova nella directory pubblicata, oppure il percorso completo.
Per un percorso completo fra virgolette usare l'operatore `&`, ad esempio
`& "C:\Tools\PST Exporter\pst-exporter.exe" --help`. Facoltativamente aggiungere
la directory pubblicata al `Path` utente, con la stessa procedura descritta
sopra; nella sola sessione corrente:

```powershell
$env:Path = "$(Resolve-Path .\artifacts\win-x64);$env:Path"
pst-exporter --help
```

**Linux x64, Bash/Zsh**:

```bash
dotnet publish src/PstExporter -c Release -r linux-x64 \
  --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=false \
  -o artifacts/linux-x64
chmod u+x artifacts/linux-x64/pst-exporter
./artifacts/linux-x64/pst-exporter --help
export PATH="$PWD/artifacts/linux-x64:$PATH"
pst-exporter --help
```

Per Linux ARM64 sostituire **sia** `linux-x64` **sia** la directory di output
con `linux-arm64`.

**macOS Apple Silicon, Bash/Zsh**:

```bash
dotnet publish src/PstExporter -c Release -r osx-arm64 \
  --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=false \
  -o artifacts/osx-arm64
chmod u+x artifacts/osx-arm64/pst-exporter
./artifacts/osx-arm64/pst-exporter --help
export PATH="$PWD/artifacts/osx-arm64:$PATH"
pst-exporter --help
```

Su Mac Intel sostituire **sia** `osx-arm64` **sia** la directory di output
con `osx-x64`. Gli `export PATH` degli esempi Unix valgono solo per la sessione:
per renderli permanenti aggiungere al profilo della shell il percorso
**assoluto** della directory pubblicata, non `$PWD` calcolato a ogni avvio.

Conservare il contenuto della directory pubblicata anche se si usa
`PublishSingleFile`: possono esserci file nativi di accompagnamento.
Non abilitare trimming o Native AOT: il backend usa funzionalità dinamiche.
Una pubblicazione per un altro RID non è una prova di esecuzione su quel sistema.

### Primo export e batch su Windows, Linux e macOS

Preparare prima una **licenza Aspose.Email per .NET valida** e un file privato
contenente solo l'access token o la password, seguendo le sezioni
[licenza](#motore-pst-alternative-e-licenza) e
[credenziali/OAuth](#credenziali-e-oauth-anche-headless).
Gli esempi usano IMAP con password: sostituire host, utente e percorsi;
il server deve permettere questa autenticazione (eventualmente app password).
Per Gmail/Graph usare invece gli esempi con token nelle sezioni successive.

**Windows, PowerShell**, dopo la pubblicazione, dalla radice del repository.
Conservare licenza e credenziali, ad esempio, in
`$env:LOCALAPPDATA\pst-exporter`, con accesso limitato al proprio account.
Non scrivere i loro valori nel comando, nel CSV o nel repository:

```powershell
New-Item -ItemType Directory -Force "$env:LOCALAPPDATA\pst-exporter" | Out-Null
New-Item -ItemType Directory -Force "$HOME\PST-Exports" | Out-Null
```

Salvare ora `imap.password` e `aspose-net.lic` nella directory privata appena
creata e limitarne l'accesso tramite **Proprietà > Sicurezza** in Esplora file.
`New-Item` crea le directory, non i file né una ACL privata aggiuntiva.
Poi avviare l'export:

```powershell
.\artifacts\win-x64\pst-exporter.exe --provider imap --host imap.example.com --user luca@example.com --password-file "$env:LOCALAPPDATA\pst-exporter\imap.password" --license "$env:LOCALAPPDATA\pst-exporter\aspose-net.lic" --output "$HOME\PST-Exports\luca.pst" --folder INBOX --verbose
```

Per un batch con percorsi Windows nel CSV:

```powershell
.\artifacts\win-x64\pst-exporter.exe batch --csv .\caselle.csv --parallel 4 --license "$env:LOCALAPPDATA\pst-exporter\aspose-net.lic" --verbose
```

**Linux e macOS, Bash/Zsh**, con la directory pubblicata aggiunta al `PATH`.
Creare le directory private:

```bash
umask 077
mkdir -p "$HOME/.config/pst-exporter" "$HOME/PST-Exports"
chmod 700 "$HOME/.config/pst-exporter" "$HOME/PST-Exports"
```

Salvare ora `imap.password` e `aspose-net.lic` in `$HOME/.config/pst-exporter`,
senza inserire segreti nella cronologia della shell. Poi proteggere i file
e avviare l'export o il batch:

```bash
chmod 600 "$HOME/.config/pst-exporter/imap.password" "$HOME/.config/pst-exporter/aspose-net.lic"
pst-exporter --provider imap --host imap.example.com --user luca@example.com \
  --password-file "$HOME/.config/pst-exporter/imap.password" \
  --license "$HOME/.config/pst-exporter/aspose-net.lic" \
  --output "$HOME/PST-Exports/luca.pst" --folder INBOX --verbose
pst-exporter batch --csv ./caselle.csv --parallel 4 \
  --license "$HOME/.config/pst-exporter/aspose-net.lic" --verbose
```

La directory di output deve esistere; scegliere un nome nuovo oppure usare
`--resume` con gli stessi parametri dopo un'interruzione. Nel CSV inserire
percorsi reali: `$HOME`, `%USERPROFILE%` e `$env:LOCALAPPDATA` **non vengono
espansi** dal batch. I percorsi relativi partono dalla directory di avvio.
Su Windows non copiare letteralmente gli esempi Bash con `\` a fine riga:
usare i comandi PowerShell su una riga o il suo continuatore backtick.
Per scartare stdout lasciando visibile il progresso usare `> $null` in
PowerShell e `>/dev/null` su Unix; `--quiet` nasconde il progresso, mai gli errori.
Controllare `$LASTEXITCODE` in PowerShell oppure `$?` in Bash/Zsh subito dopo
l'eseguibile: 0 successo, 1 errore, 130 annullamento.

### Manutenzione delle dipendenze

Le dipendenze sono bloccate in `packages.lock.json`: Aspose.Email 26.10.0,
MailKit 5.0.0 e una sostituzione esplicita di
`System.Security.Cryptography.Pkcs` allineata alla patch .NET 10.
Per gli aggiornamenti modificare le versioni,
rigenerare i lock e ripetere i controlli:

```bash
dotnet list src/PstExporter package --vulnerable --include-transitive
dotnet format PstExporter.slnx --verify-no-changes --no-restore
dotnet run --project tests/PstExporter.Tests -c Release
```

Il restore controlla gli avvisi NuGet anche transitivi e tratta gli avvisi come
errori. L'assenza di vulnerabilità note non è una certificazione di sicurezza.

## Motore PST, alternative e licenza

Aspose.Email è una dipendenza **commerciale**, non un requisito del formato PST.
È stato mantenuto per la scrittura Unicode multipiattaforma, la conversione
MIME/allegati e le categorie. La variante nativa .NET è stata provata su Linux
con il nuovo runtime e OpenSSL di sistema.

[libpff](https://github.com/libyal/libpff) è un lettore, non un sostituto diretto
per la scrittura. Il progetto MIT
[ostpst/ost2pst](https://github.com/Ahright11/ost2pst) non è stato qualificato
come sostituto equivalente per categorie e proprietà MAPI/compatibilità Outlook.
Outlook COM è escluso perché richiede Windows e Outlook. Questa versione
**non elimina il costo del backend**.

1. Consultare [prezzi Aspose.Email per .NET](https://purchase.aspose.com/pricing/email/net/)
   e [tipi di licenza](https://purchase.aspose.com/policies/license-types/).
   Verificare installazioni, sviluppatori e uso parallelo con il fornitore.
2. Per una prova chiedere una [licenza temporanea](https://purchase.aspose.com/temporary-license/)
   selezionando **Aspose.Email for .NET**. La pagina del fornitore indica
   requisiti e durata; per la richiesta è necessario un indirizzo aziendale.
3. Scaricare il file XML firmato, senza modificarlo, e conservarlo fuori dal
   repository. Su Linux:

   ```bash
   mkdir -p "$HOME/.config/pst-exporter"
   chmod 700 "$HOME/.config/pst-exporter"
   install -m 600 /percorso/licenza.lic "$HOME/.config/pst-exporter/aspose-net.lic"
   ```

4. Passare `--license "$HOME/.config/pst-exporter/aspose-net.lic"` a ogni
   processo, o come default del batch. La CLI applica localmente il file con
   `License.SetLicense` prima di contattare la casella. Non serve un codice
   di attivazione nella CLI. Vedere la
   [documentazione sulla licenza](https://docs.aspose.com/email/net/licensing/).

Per errori verificare percorso, permessi, prodotto **.NET**, validità e diritto
agli aggiornamenti della versione usata; contattare il
[fornitore](https://about.aspose.com/contact/). Non pubblicare la licenza.

## Credenziali e OAuth, anche headless

Passare **esattamente una** delle opzioni `--token-file`, `--token-env`,
`--password-file`, `--password-env`, oppure, **solo per Gmail con rinnovo
automatico**, `--refresh-token-file`/`--refresh-token-env` insieme a
`--oauth-client-file CLIENT.json`. I file token/password contengono solo il valore, con
eventuale newline finale; le opzioni `*-env` ricevono il **nome** della variabile.
Non sono accettati token/password direttamente negli argomenti.

La CLI non apre browser e non esegue il consenso iniziale. Un browser
può essere usato su un'altra macchina per autorizzare l'account.
**Gmail con refresh token rinnova automaticamente l'access token**; con
`--token-file`/`--token-env` il rinnovo rimane esterno, anche per Microsoft 365
e IMAP. In questa modalità manuale il token di accesso viene
**riletto dal file/ambiente a ogni richiesta HTTP o riconnessione
IMAP**: un rinnovatore esterno può aggiornarlo durante un lavoro lungo.
Usare una sostituzione atomica del token file, non riscriverlo mentre è letto.
Un processo esterno non può cambiare l'ambiente di un processo già avviato:
per rinnovo durante l'esportazione preferire il file.

### Gmail

1. In [Google Cloud Console](https://console.cloud.google.com/) abilitare Gmail
   API e configurare Google Auth platform, consenso e pubblico. Se l'app è
   External/Testing aggiungere l'account fra gli utenti di test.
2. Configurare lo scope **`https://www.googleapis.com/auth/gmail.readonly`**.
   È uno [scope ristretto](https://developers.google.com/workspace/gmail/api/auth/scopes):
   app pubbliche e policy Workspace possono richiedere verifiche/amministratore.
3. Per ottenere il consenso iniziale usare [OAuth Playground](https://developers.google.com/oauthplayground/).
   Creare un client OAuth **Web application** nel proprio progetto, con redirect
   `https://developers.google.com/oauthplayground`, e nelle impostazioni del
   Playground scegliere **Use your own OAuth credentials**, inserendo ID e
   secret del proprio client. Scaricare il JSON del client e conservarlo
   privatamente fuori dal repository. Se Google mostra il secret solo alla
   creazione, salvarlo in quel momento. Configurare **OAuth endpoints: Google**,
   **Access type: Offline** e **Force prompt: Consent Screen**.
4. Inserire lo scope, autorizzare **la stessa casella di `--user`**, scambiare il
   codice con **Exchange authorization code for tokens** e salvare **solo il
   refresh token** in un file privato, ad esempio `gmail.refresh-token`.
   Non salvare la risposta JSON completa in questo file. Il refresh token deve
   essere stato emesso per lo **stesso client OAuth** del JSON.
   Se manca, ripetere il consenso offline secondo la
   [documentazione Google](https://developers.google.com/identity/protocols/oauth2/web-server#offline).

Il JSON **da solo non autorizza la casella**: identifica l'applicazione, mentre
il refresh token rappresenta l'autorizzazione dell'utente. Sono supportati i
JSON Google con sezione `web` oppure `installed`; un client Desktop `installed`
richiede un consenso iniziale ottenuto con il suo flusso OAuth, non con il
redirect Web del Playground descritto sopra. I JSON **service account** non sono
supportati: per Workspace la delega di dominio richiede una configurazione
amministrativa e un flusso diverso, non implicito in questa procedura.

#### Export Gmail con rinnovo automatico

Su Linux/macOS proteggere i file (su Windows usare ACL private per il proprio
account), poi avviare con i riferimenti ai due file:

```bash
chmod 600 "$HOME/.config/pst-exporter/client_secret_gmail.json" \
  "$HOME/.config/pst-exporter/gmail.refresh-token"
pst-exporter --provider gmail --user anna@example.com \
  --oauth-client-file "$HOME/.config/pst-exporter/client_secret_gmail.json" \
  --refresh-token-file "$HOME/.config/pst-exporter/gmail.refresh-token" \
  --license "$HOME/.config/pst-exporter/aspose-net.lic" \
  --output "$HOME/PST-Exports/anna.pst" --verbose
```

Su Windows, PowerShell, dalla radice del repository dopo `dotnet publish`:

```powershell
.\artifacts\win-x64\pst-exporter.exe --provider gmail --user anna@example.com --oauth-client-file "$env:LOCALAPPDATA\pst-exporter\client_secret_gmail.json" --refresh-token-file "$env:LOCALAPPDATA\pst-exporter\gmail.refresh-token" --license "$env:LOCALAPPDATA\pst-exporter\aspose-net.lic" --output "$HOME\PST-Exports\anna.pst" --verbose
```

Directory di output e file privati devono già esistere. Non aggiungere
`--token-file`/`--token-env` a questi comandi. In alternativa
`--refresh-token-env NOME` legge il refresh token dall'ambiente già configurato
del processo, senza passarne il valore negli argomenti.

La CLI ottiene l'access token all'avvio della prima richiesta Gmail e lo
conserva **solo in memoria**, senza creare file di cache o modificare il JSON
o il refresh token. Lo rinnova usando `expires_in`, fino a 60 secondi prima
della scadenza, durante le richieste successive: non occorre un timer o un
processo esterno per un export di molte ore/giorni. Dopo un HTTP 401 tenta
**un solo rinnovo aggiuntivo per richiesta**; non rinnova su HTTP 403.
Il client JSON e il refresh token vengono riletti a ogni rinnovo.
Usare sostituzioni atomiche se si aggiornano i file durante l'esportazione.

Lo scambio usa soltanto `https://oauth2.googleapis.com/token` su TLS verificato;
gli URL eventualmente contenuti nel JSON non vengono usati e i redirect non
vengono seguiti. Timeout, 429 e 5xx usano lo stesso budget di retry limitato
delle richieste API, senza loop di rinnovo illimitati. `--verbose` segnala i
rinnovi senza stampare segreti. Ogni figlio CSV ha una cache indipendente:
il JSON client può essere condiviso, il refresh token deve corrispondere alla
casella della riga. Nel CSV usare `oauth_client_file` e `refresh_token_file`
oppure `refresh_token_env`; il JSON client può anche essere un default batch:

```bash
pst-exporter batch --csv gmail.csv --parallel 4 \
  --oauth-client-file "$HOME/.config/pst-exporter/client_secret_gmail.json" \
  --license "$HOME/.config/pst-exporter/aspose-net.lic" --verbose
```

In un CSV misto Gmail/Graph/IMAP specificare `oauth_client_file` soltanto nelle
righe Gmail con refresh token, anziché come default dell'intero batch.
La modalità esistente con **solo access token** resta disponibile tramite
`--token-file`/`--token-env`, ma necessita di rinnovo esterno.

**Il refresh token non è una credenziale eterna.** Per un'app External con
stato **Testing**, Google normalmente limita il refresh token con scope Gmail
a **7 giorni**. I token ottenuti usando il client predefinito del Playground
vengono revocati dopo **24 ore**: usare sempre il proprio client. Per migrazioni
lunghe verificare stato di pubblicazione, requisiti di verifica e policy
Workspace, senza presumere che passare a Production elimini ogni limitazione.
Revoca del consenso, cambio password e policy amministrative possono
invalidare il refresh token. Vedere i
[limiti Google](https://developers.google.com/identity/protocols/oauth2#expiration).
Un errore `invalid_grant` interrompe il lavoro senza retry ciechi: ottenere un
nuovo consenso, sostituire il refresh token e riprendere con `--resume`.
Cambiare metodo di autenticazione non invalida i messaggi già acquisiti.

### Microsoft 365

Usare un token con audience Microsoft Graph e permesso delegato **`Mail.Read`**;
per caselle condivise possono servire `Mail.Read.Shared` e accesso delegato alla
casella. Le autorizzazioni applicative `Mail.Read` richiedono consenso
amministrativo e restrizioni sulle caselle autorizzate. Vedere
[autorizzazioni Graph](https://learn.microsoft.com/graph/permissions-reference#mailread).

Il [device-code flow](https://learn.microsoft.com/entra/identity-platform/v2-oauth2-device-code)
per client pubblici può consentire l'autorizzazione da un browser separato;
client, tenant e policy devono permetterlo. Gestire acquisizione
e rinnovo esternamente, proteggendo refresh token e configurazione del client.
Il rinnovo integrato descritto sopra è **solo Gmail**: non passare il client
Google o `--refresh-token-file` a `--provider m365`.
**Non usare un token con scope IMAP al posto del token Graph.**

### IMAP generico

TLS implicito, porta predefinita 993, certificato verificato; non sono
implementati STARTTLS, connessioni non cifrate o bypass del certificato.
Supporta password e OAuth XOAUTH2; lo scope OAuth dipende dal server.
Le cartelle vengono aperte in sola lettura e il contenuto richiesto con
`BODY.PEEK`, senza segnare i messaggi come letti.
I metadati vengono richiesti a gruppi di 100 UID, evitando una richiesta
aggiuntiva per ogni messaggio.

## Esempi e parametri

```bash
pst-exporter --provider gmail --user anna@example.com \
  --token-file /run/secrets/anna.token --license /etc/pst-exporter/aspose-net.lic \
  --output /export/anna.pst --max-size 2G --verbose

pst-exporter --provider m365 --user mario@example.com \
  --token-file /run/secrets/mario.token --license /etc/pst-exporter/aspose-net.lic \
  --output /export/mario.pst

pst-exporter --provider imap --host imap.example.com --user luca@example.com \
  --password-file /run/secrets/luca.password --license /etc/pst-exporter/aspose-net.lic \
  --output /export/luca.pst --folder INBOX --folder Archivio
```

La directory di destinazione deve esistere. `--help` elenca tutti gli argomenti.
`--host` e `--port` sono solo IMAP. `--timeout` è in secondi, predefinito 120;
`--retries` indica retry **oltre il primo tentativo**, predefinito 3.
Disconnessioni, timeout, HTTP 429 e 5xx sono ritentati con backoff e jitter;
`Retry-After` è considerato con attesa massima di 60 secondi.
Gmail ritenta anche HTTP 403 con motivo `rateLimitExceeded`,
`userRateLimitExceeded` o `RATE_LIMIT_EXCEEDED`, con attesa di almeno un secondo.
Non interpreta tutti i 403 come token scaduti: quota giornaliera, policy del
dominio e scope insufficienti sono errori distinti e non causano retry ciechi.
Errori di credenziale, autorizzazione e integrità non sono ritentati.

Senza `--folder` vengono esportate tutte le cartelle IMAP selezionabili,
le cartelle Graph esposte dall'API, oppure tutti i messaggi Gmail, compresi
Spam e Cestino. Più etichette Gmail selezionate significano unione dei risultati.
Le cartelle vuote vengono ricreate.

Gmail deduplica tramite ID messaggio; Graph richiede ID immutabili; IMAP
usa cartella, UIDVALIDITY e UID. Con Gmail:
`--gmail-labels categories` crea una copia in `Inbox` con le etichette come
categorie. `folders` crea sottocartelle per le etichette personalizzate.
`--gmail-multiple duplicate` crea una copia per etichetta; `first` sceglie
la prima ordinata alfabeticamente, senza distinzione di maiuscole. Le etichette
di sistema non creano sottocartelle; senza etichette personalizzate si usa `Inbox`.

`--max-size` accetta byte oppure K/M/G/T, base 1024: vengono pubblicati
`nome.part001.pst`, `nome.part002.pst`, ecc.; senza limite, `nome.pst`.
Il limite riguarda **i PST finali reali**, non la somma dei messaggi.
Il writer aggiunge normalmente e ricostruisce soltanto la parte che raggiunge
il limite: non copia l'intero PST a ogni messaggio. Una copia che non entra in
un PST vuoto causa errore esplicito; è possibile riprendere con limite maggiore
se la pubblicazione non è stata ancora preparata.

## Progresso, recupero e dati sensibili

Il progresso va su **stderr**, immediatamente e ogni 5 secondi anche durante
attese. Mostra fase, originali acquisiti, byte MIME, copie scritte, parte PST e
tempo trascorso; non inventa una percentuale. `--progress-interval` cambia
l'intervallo; `--verbose` aggiorna anche per messaggio, `--quiet` nasconde solo
il progresso, **mai gli errori**.

```bash
umask 077
pst-exporter ... --verbose >export.out 2>export.log
pst-exporter ... >/dev/null       # il progresso resta visibile
pst-exporter ... >/dev/null 2>&1  # nasconde anche stderr; resta il codice di uscita
```

L'acquisizione conserva prima originali MIME e metadati nella directory privata
**`OUTPUT.pst.work`**, con journal durevole e hash SHA-256. Poi costruisce i PST,
controlla il conteggio delle copie, dimensioni e hash e prepara la pubblicazione.
I nomi finali appaiono solo durante la pubblicazione; un file già apparso non
significa che l'intero lavoro sia terminato.

In caso di errore/Ctrl+C il lavoro resta disponibile:

```bash
# Stessi parametri e destinazione; aggiornare prima il token se scaduto
pst-exporter ... --resume
```

Gli originali già registrati e verificati non vengono riscaricati. Se
l'acquisizione era completa si salta la rete; una scrittura PST interrotta viene
ricostruita dagli originali, non ripresa dal singolo append. La pubblicazione
interrotta accetta le parti già spostate **solo se corrispondono al piano salvato**.
Non sovrascrive file esistenti né adotta risultati estranei. UIDVALIDITY cambiato,
parametri di sorgente diversi o dati alterati richiedono verifica/nuovo lavoro.
Il limite non può cambiare se esiste già un piano di pubblicazione.

Dopo il successo vengono rimossi gli originali temporanei; `--keep-work` li
conserva. Non cancellare manualmente `.work` prima di avere verificato il risultato.
Per lo spazio prevedere MIME originali **più** PST, eventuali copie multi-etichetta
e una parte aggiuntiva durante il rollover. La memoria contiene un messaggio
alla volta e metadati/identificatori; non l'intera casella in MIME.

PST e staging contengono **dati in chiaro**: i permessi non sono cifratura.
Usare storage affidabile cifrato, directory private e backup adeguati.
Su Unix il lavoro è 700 e i file 600; su Windows viene creata una ACL privata
per l'utente corrente, che si propaga ai nuovi file. Proteggere anche CSV,
credenziali e log; amministratori/root restano fuori da questa protezione.
Non vengono inviati dati a servizi di conversione né registrati contenuti,
oggetti, indirizzi o token nei log diagnostici. I risultati su stdout includono
i percorsi scelti dall'utente.

Esporta posta e allegati, non calendari, contatti o regole. Non è uno snapshot
transazionale: evitare modifiche contemporanee alla casella. Un guasto del
filesystem o perdita fisica dei dati non è risolvibile da un checkpoint:
il comando rileva incongruenze anziché dichiarare successo.
Codici: 0 successo, 1 errore, 130 annullamento.

## Troubleshooting Gmail e log Windows

**Non riavviare l'export ogni pochi secondi.** Con l'eseguibile aggiornato,
i limiti temporanei riconosciuti vengono gestiti automaticamente dentro la
richiesta che ha fallito, senza riscaricare i messaggi già acquisiti.
Gli errori e `--verbose` riportano **HTTP e motivo riconosciuto**, per esempio
`HTTP 403; motivo=userRateLimitExceeded`. Vengono letti i formati Gmail
`error.errors` e Google RPC `ErrorInfo`, ma non vengono stampati messaggi
liberi, metadati del provider, URL delle richieste o credenziali.
Un motivo sconosciuto compare come `non riconosciuto`, non come testo grezzo.

Ripubblicare la versione aggiornata prima di riprovare: ricompilare i sorgenti
non aggiorna un vecchio `.exe` copiato in un'altra directory. Su Windows,
dalla radice del repository:

```powershell
dotnet publish src/PstExporter -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=false -o artifacts/win-x64
```

Eseguire `.\artifacts\win-x64\pst-exporter.exe` con **gli stessi parametri e
destinazione del lavoro precedente**, aggiungendo `--resume`, usando
`--retries 10` e mantenendo `--verbose`. Non duplicare opzioni già presenti.
Dieci retry consentono attese più lunghe rispetto ai tre predefiniti, ma
restano un limite: una quota o indisponibilità prolungata termina con errore
esplicito e conserva il checkpoint, non entra in un loop infinito.
Limitare i lavori paralleli e non esportare contemporaneamente la stessa
casella con più processi se si incontrano limiti per utente.

Per catturare il log aggiungere `2>export.log` al comando. **Nella stessa
console, immediatamente dopo l'eseguibile**, salvare il codice:

```powershell
$exportExitCode = $LASTEXITCODE
Write-Host "ExitCode=$exportExitCode"
Get-Content .\export.log -Tail 30
```

Windows PowerShell 5.1 può formattare stderr con `NativeCommandError` e scrivere
il file in UTF-16: questa intestazione, da sola, non significa un crash.
Se si avvia tramite uno script wrapper, il wrapper deve propagare il codice
dell'exporter (ad esempio `exit $exportExitCode`), non soltanto terminare con 0.
Non dedurre il codice dell'export da un altro comando o da un'altra console.

| Motivo | Azione |
| --- | --- |
| HTTP 403 `rateLimitExceeded` / `userRateLimitExceeded` / `RATE_LIMIT_EXCEEDED` | Attendere i retry automatici; se esauriti, controllare quote e concorrenza. |
| HTTP 403 `dailyLimitExceeded` / `QUOTA_EXCEEDED` | Verificare quote del progetto Google Cloud; il rinnovo del token non risolve una quota. |
| HTTP 403 `domainPolicy` | Verificare le policy con l'amministratore Workspace. |
| HTTP 403 `insufficientPermissions` / `ACCESS_TOKEN_SCOPE_INSUFFICIENT` | Ottenere il consenso con `gmail.readonly` e aggiornare il refresh token. |
| HTTP 401 dopo il rinnovo | Verificare consenso, credenziali e casella autorizzata. |
| HTTP 403 con motivo non riconosciuto | Conservare il codice HTTP e il log anonimizzato; non ripetere ciecamente l'export. |

Riferimento: [errori Gmail](https://developers.google.com/workspace/gmail/api/guides/handle-errors).
Conservare `.work` e usare `--resume` dopo aver risolto gli errori permanenti.
Il log può contenere il comando aggiunto dalla shell: anonimizzarlo prima di
condividerlo, senza allegare file token, client JSON o licenza. `export.log`
è ignorato da Git, ma ciò non rende il suo contenuto sicuro da pubblicare.

## Batch CSV parallelo nativo

Il batch non richiede script o shell aggiuntive. Le colonne corrispondono agli
argomenti con `_` al posto di `-`; **solo riferimenti a credenziali**, mai i valori:

```csv
provider,user,output,token_file,max_size
m365,mario@example.com,/export/mario.pst,/run/secrets/mario.token,2G
gmail,anna@example.com,/export/anna.pst,/run/secrets/anna.token,2G
```

```bash
pst-exporter batch --csv caselle.csv --parallel 4 \
  --license /etc/pst-exporter/aspose-net.lic --verbose
```

Valida tutte le righe prima di avviare processi, limita la concorrenza
(`--parallel` 1–64, default 4), non usa una shell per costruire i comandi e
restituisce errore se anche un solo lavoro fallisce. Ogni figlio ha il proprio
checkpoint e identificatore nei log; Ctrl+C termina anche i figli.
Le destinazioni e i nomi base/parti non devono sovrapporsi. Limitare il
parallelismo in base a disco, memoria e quote del provider.

Default batch: `--license`, `--max-size`, `--timeout`, `--retries`, `--oauth-client-file`,
`--progress-interval`, `--verbose`, `--quiet`, `--resume`, `--keep-work`.
Le celle non vuote li sostituiscono; vuote li ereditano. I booleani sono
`true/false` o `1/0`. Per IMAP aggiungere `host` e `password_file`/`password_env`.
`folder` specifica una cartella; `folders_json` un array JSON per più cartelle,
con quoting CSV standard, ad esempio `"[""INBOX"",""Archivio""]"`.
Percorsi relativi sono risolti rispetto alla directory da cui si avvia il batch.

## Verifiche e limiti della qualificazione

```bash
dotnet run --project tests/PstExporter.Tests -c Release
```

Il test runner è un eseguibile: **`dotnet test` non esegue questi test**.
Usa esclusivamente dati sintetici, PST reali in modalità di valutazione,
HTTP simulato e un server IMAP TLS locale. Verifica MIME/allegati, Unicode,
destinatari, categorie, flag/date, cartelle vuote, 1.000 messaggi senza copie
integrali per append, split effettivo, retry, certificati, UIDVALIDITY,
checkpoint, collisioni, annullamento e CSV.
Verifica inoltre rinnovo OAuth Gmail con orologio simulato su più giorni,
recupero 401 limitato, revoca del refresh token, errori del token endpoint,
scadenze anticipate, endpoint fisso e assenza di segreti nei log.

Verificati localmente Linux x64 e il nuovo eseguibile self-contained con il
runtime aggiornato/OpenSSL di sistema. La CI è predisposta per Linux, Windows
e macOS, **non è stata eseguita da questa sessione**. Restano da qualificare
esportazioni reali con licenza .NET compatibile, grandi caselle rappresentative
e apertura con un lettore indipendente/Outlook. La versione di valutazione può
modificare i messaggi sintetici; non prova la fedeltà completa di un export
commerciale. Stato e verifiche pendenti sono in `TODO.md`.
