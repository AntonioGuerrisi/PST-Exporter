# PST Exporter

CLI non interattiva per esportare **una casella per processo** in PST Unicode,
su Linux headless, Windows e macOS, **senza Outlook**.
Supporta Gmail API, Microsoft Graph e IMAP generico su TLS.
Include batch CSV parallelo, progresso periodico, retry e checkpoint verificati.

Il progetto utilizza **C# e .NET 10 LTS** con Aspose.Email per la scrittura PST.
**Serve una licenza Aspose.Email per .NET**: l'esportazione reale non utilizza
mai la modalità di valutazione.

## Installazione e distribuzione

Installare l'[SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).
`global.json` parte dall'SDK qualificato 10.0.404 e accetta aggiornamenti stabili
della linea 10.0, con avanzamento alle feature band aggiornate.

```bash
dotnet restore PstExporter.slnx --locked-mode
dotnet build PstExporter.slnx -c Release --no-restore
dotnet run --project src/PstExporter -- --help

# Eseguibile Linux x64 con runtime incluso
dotnet publish src/PstExporter -c Release -r linux-x64 \
  --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=false \
  -o artifacts/linux-x64
./artifacts/linux-x64/pst-exporter --help
```

Per usare il nome breve, aggiungere la directory pubblicata al `PATH`:

```bash
export PATH="$PWD/artifacts/linux-x64:$PATH"
```

Per Windows usare `win-x64`; per macOS `osx-arm64` oppure `osx-x64`;
per Linux ARM64 `linux-arm64`. Cambiare anche la directory `-o`.
Conservare il contenuto della directory pubblicata. Non abilitare trimming o
Native AOT: il backend usa funzionalità dinamiche.

Una pubblicazione self-contained non richiede un runtime .NET installato, ma
rimangono le [dipendenze native del sistema .NET](https://learn.microsoft.com/dotnet/core/install/linux):
su Linux utilizzare una distribuzione supportata con **OpenSSL 3**, ICU,
certificati CA e librerie di sistema aggiornati. Non sono inclusi OpenSSL o ICU.

Gli override `CLR_OPENSSL_VERSION_OVERRIDE` incompatibili con OpenSSL 3 vengono
rifiutati prima di iniziare l'esportazione.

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
`--password-file`, `--password-env`. I file contengono solo il valore, con
eventuale newline finale; le opzioni `*-env` ricevono il **nome** della variabile.
Non sono accettati token/password direttamente negli argomenti.

La CLI non apre browser, non acquisisce e non rinnova i token. Un browser
può essere usato su un'altra macchina per autorizzare l'account. Il token di
accesso viene **riletto dal file/ambiente a ogni richiesta HTTP o riconnessione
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
3. Per una prova manuale usare [OAuth Playground](https://developers.google.com/oauthplayground/).
   Creare un client OAuth **Web application** nel proprio progetto, con redirect
   `https://developers.google.com/oauthplayground`, e nelle impostazioni del
   Playground scegliere **Use your own OAuth credentials**.
4. Inserire lo scope, autorizzare **la stessa casella di `--user`**, scambiare il
   codice e salvare **solo l'access token** in un file privato.
   Il JSON del client e il refresh token non sono il token file della CLI.

Per automatizzare utilizzare il flusso OAuth
dell'organizzazione e il
[token endpoint Google](https://developers.google.com/identity/protocols/oauth2/web-server#offline),
con un rinnovatore esterno sicuro. Il refresh token non va passato all'exporter.
Scadenza dell'access token e scadenza del consenso Testing sono distinte.
Per Workspace la delega di dominio richiede una configurazione amministrativa;
non è implicita in questa procedura.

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

Default batch: `--license`, `--max-size`, `--timeout`, `--retries`,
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

Verificati localmente Linux x64 e il nuovo eseguibile self-contained con il
runtime aggiornato/OpenSSL di sistema. La CI è predisposta per Linux, Windows
e macOS, **non è stata eseguita da questa sessione**. Restano da qualificare
esportazioni reali con licenza .NET compatibile, grandi caselle rappresentative
e apertura con un lettore indipendente/Outlook. La versione di valutazione può
modificare i messaggi sintetici; non prova la fedeltà completa di un export
commerciale. Stato e verifiche pendenti sono in `TODO.md`.
