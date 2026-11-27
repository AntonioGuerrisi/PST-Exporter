# PST Exporter: stato e qualificazione

## Stato attuale

CLI C#/.NET 10 con Gmail API, Graph e IMAP, verificata con messaggi sintetici
su Linux x64.

**Blocco per l'uso reale:** serve una licenza Aspose.Email per .NET compatibile, eventualmente
temporanea per qualificare il prodotto. La CLI rifiuta di esportare senza una
licenza valida; il test runner usa esplicitamente la valutazione solo con
messaggi sintetici.

## Vincoli mantenuti

- CLI non interattiva, tutti i parametri come argomenti, una casella per processo.
- Batch CSV parallelo nativo, senza script esterni o Outlook come prerequisiti.
- Linux headless, architettura multipiattaforma Windows/macOS.
- Runtime supportato e aggiornato, OpenSSL 3 su Linux e dati convertiti localmente.
- Permessi privati, sola lettura, certificati verificati e diagnostica sanitizzata.
- Progresso durante le attese, retry limitati, originali durevoli e ripresa.

## 1. Stack e distribuzione

- [x] Confrontare Aspose nativo con alternative: libpff è un lettore;
  ostpst non è qualificato per fedeltà MAPI/categorie; Outlook COM è escluso.
- [x] Qualificare SDK .NET 10.0.404 e runtime 10.0.15 su Linux x64.
- [x] Scrivere/rileggere PST Unicode sintetici con Aspose.Email 26.10.0
  e librerie di sistema aggiornate.
- [x] Rifiutare licenze incompatibili, senza fallback alla valutazione.
- [x] Usare MailKit 5.0.0 e Pkcs 10.0.15.
- [x] Bloccare dipendenze/RID e includere audit NuGet transitivo nel restore.
- [x] Pubblicare eseguibile Linux x64 self-contained.
- [x] Predisporre CI Linux/Windows/macOS con action fissate a commit.
- [ ] Qualificare una licenza .NET valida e l'esportazione commerciale.
- [ ] Eseguire realmente CI Windows/macOS e verificare le rispettive
  distribuzioni; la sola compilazione non le qualifica.
  La CI Windows ha segnalato un EOF nel test IMAP TLS: la fixture ora importa
  la chiave in un contenitore utente compatibile con Schannel e rende visibili
  gli errori inattesi del server. Attendere la conferma del nuovo run Windows.
- [ ] Qualificare i RID ARM64 e documentare eventuali limiti nativi emersi.

**Manutenzione:** mantenere SDK/runtime/librerie supportati e aggiornati.
Gli aggiornamenti SDK possono cambiare dipendenze implicite: rigenerare i lock
deliberatamente, poi verificare restore bloccato, audit e test. L'assenza di
avvisi NuGet noti non equivale a un audit di sicurezza completo.

## 2. Acquisizione e fedeltà

- [x] Separare sorgenti, originali/metadati, writer e pubblicazione.
- [x] Gmail API `gmail.readonly`, paginazione, Spam/Cestino e selezione etichette.
- [x] Graph `Mail.Read`, gerarchia anche vuota, paginazione e ID immutabili.
- [x] IMAP TLS verificato, `EXAMINE`, `BODY.PEEK` e controllo UIDVALIDITY.
- [x] Raggruppare i metadati IMAP per ridurre i round-trip, saltando gli UID
  già acquisiti prima di richiederne metadati e corpo.
- [x] Credenziali da file/ambiente, rilette per richiesta/riconnessione.
- [x] Rinnovo automatico Gmail con JSON client OAuth web/installed e refresh
  token da file/ambiente; cache solo in memoria, scadenza anticipata e
  recupero 401 limitato. Nessun browser, service account o segreto negli argomenti.
- [x] Integrare riferimenti OAuth in CLI/CSV e documentare consenso offline,
  limiti Testing/Playground e recupero dopo revoca. Graph/IMAP mantengono il
  rinnovo esterno; il JSON client da solo non autorizza una casella.
- [x] Errori OAuth espliciti e ripresa dopo rinnovo esterno.
- [x] Conservare originali MIME con SHA-256; verificare corpo, allegato binario,
  Unicode, destinatari, categorie, letto/non letto, bozza e data nel PST.
- [x] Gmail categorie/cartelle, duplicazione/prima etichetta e deduplica.
- [x] Documentare scope e procedure OAuth.
- [ ] Verificare fedeltà commerciale con campioni rappresentativi e licenza
  .NET valida: MIME complessi, allegati grandi e contenuti particolari.
- [ ] Aprire e confrontare PST con un lettore indipendente e, dove disponibile,
  Outlook. Non è un prerequisito del comando.

## 3. Osservabilità

- [x] Progresso immediato e periodico su stderr, anche durante attese.
- [x] Fase, originali acquisiti, byte MIME, copie, parte PST e tempo trascorso.
- [x] Nessuna percentuale inventata; fasi ripetute non producono una riga
  per messaggio in modalità normale.
- [x] `--verbose`, `--quiet`, intervallo configurabile e log utilizzabili
  in parallelo con identificatore del lavoro.
- [x] Errori visibili anche con `--quiet`; risultati finali su stdout.
- [x] Verificare che i messaggi d'errore non riportino dati/token del provider.
- [x] Documentare redirezione stdout/stderr e permessi dei log.

## 4. Esportazioni importanti

- [x] Originali progressivi su disco, senza MIME dell'intera casella in memoria.
- [x] Retry con backoff/jitter per timeout, disconnessioni, 429 e 5xx.
- [x] Evitare retry IMAP annidati che moltiplichino il limite configurato.
- [x] Checkpoint con identità, ID stabili, journal e verifica degli hash.
- [x] Riparare la coda del journal interrotta; rifiutare corruzione interna.
- [x] Riprendere acquisizione senza riscaricare originali completati.
- [x] Ricostruire PST interrotti dagli originali; riprendere pubblicazione
  verificando hash/dimensioni delle parti già spostate.
- [x] Rifiutare destinazioni estranee, sovrascritture e percorsi di checkpoint
  non canonici; lock esclusivo per la stessa destinazione.
- [x] Eliminare la copia integrale per ogni inserimento: ricostruzione soltanto
  della parte al rollover.
- [x] Verificare dimensioni reali e conteggio delle copie prima di pubblicare.
- [x] Errore per messaggio troppo grande e ripresa con limite maggiore prima
  della preparazione del piano di pubblicazione.
- [x] Ctrl+C, conservazione su errore, `--keep-work` e pulizia dopo successo.
- [x] Directory 700/file 600 Unix; ACL private Windows implementate.
- [x] Batch CSV con quoting, preflight, limiti paralleli e codici di uscita.
- [ ] Misurare grandi caselle rappresentative: rete, disco, memoria e tempo
  complessivo. Il test da 1.000 piccoli messaggi sintetici impiega circa
  10 secondi in questo ambiente e non qualifica milioni di messaggi.
- [ ] Verificare effettivamente le ACL su Windows e i dettagli macOS.

## 5. Verifiche riproducibili

```bash
dotnet restore PstExporter.slnx --locked-mode
dotnet build PstExporter.slnx -c Release --no-restore
dotnet format PstExporter.slnx --verify-no-changes --no-restore
dotnet run --project tests/PstExporter.Tests -c Release
dotnet list src/PstExporter package --vulnerable --include-transitive
```

Il runner è una console, non un progetto `dotnet test`.

- [x] Test con PST veri sintetici e rilettura, anche da runner self-contained.
- [x] Simulare HTTP senza dati reali e rifiutare nextLink fuori dal provider.
- [x] Server IMAP TLS locale: interruzione e riconnessione, sola lettura,
  UIDVALIDITY cambiato e rifiuto del certificato non attendibile.
- [x] Timeout, rate limit, 401 senza retry con access token manuale,
  token file aggiornato per richiesta.
- [x] Simulare rinnovi Gmail durante l'acquisizione e dopo più giorni, cache e
  scadenza, recupero 401 limitato, 403, invalid_grant, retry 429/5xx,
  risposte OAuth malformate, endpoint fisso e protezione segreti.
- [x] Distinguere HTTP 401/403 e motivi Gmail sanitizzati; ritentare soltanto
  i 403 con limiti temporanei riconosciuti (anche Google RPC ErrorInfo).
  Verificare acquisizione senza riavvio, budget retry, errori permanenti,
  assenza di payload nei log e separazione dalle regole Graph.
- [x] Documentare ripubblicazione dell'eseguibile, --resume/--retries 10,
  log PowerShell e cattura immediata del codice di uscita.
- [x] Generare un pacchetto Windows x64 aggiornato per il troubleshooting;
  la compilazione non sostituisce la prova su Windows e su una casella reale.
  L'utente ha confermato il funzionamento della correzione; restano separate
  le qualificazioni complete di fedelta e grandi caselle.
- [ ] Qualificare il rinnovo OAuth con un consenso Gmail reale autorizzato;
  i test del token endpoint e della migrazione prolungata sono sintetici.
- [x] Split, messaggio troppo grande, collisioni, pubblicazione interrotta,
  checkpoint alterato, lock, annullamento, heartbeat e CSV.
- [x] README aggiornato: build/deploy, licenza, scope/API, CSV e recupero.
- [x] Documentare installazione SDK, diagnosi PATH, avvio da sorgenti e
  pubblicazione/primo export per Windows, Linux e macOS, con sintassi shell
  distinta. Le istruzioni non sostituiscono la qualificazione delle piattaforme.
- [ ] Prove reali autorizzate e con licenza valida, incluse quote/rate limit dei
  provider su lavori prolungati.

## Revisioni

Usare **Conventional Commits** e creare un commit soltanto su richiesta.
Le verifiche pendenti sopra
sono qualificazioni esplicitamente non eseguite, non risultati presunti.
