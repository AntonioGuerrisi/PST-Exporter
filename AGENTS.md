# Istruzioni per gli agenti

## Prima di lavorare

- Leggere `README.md` e `TODO.md` per funzionalità, vincoli e qualificazione.
- Lo stack è C#/.NET 10; la qualificazione Linux sintetica non equivale
  a una prova con licenza commerciale o su tutte le piattaforme.
- Aggiornare `TODO.md` quando cambiano decisioni, dipendenze, blocchi o risultati.
  Segnare completati soltanto i punti effettivamente implementati e verificati.
- Non interrompere esportazioni in corso né modificare il loro ambiente per
  validare nuove implementazioni.
- Preservare modifiche dell'utente ed evitare cambiamenti estranei al compito.

## Requisiti architetturali

- Mantenere una CLI non interattiva, una casella per processo e tutti i parametri
  tramite argomenti, per consentire batch e parallelizzazione da CSV.
- Generare PST direttamente anche su Linux headless; Outlook non può essere
  un prerequisito.
- Mantenere il progetto C#/.NET multipiattaforma Linux/Windows/macOS.
- Usare runtime e librerie supportati, con patch aggiornate. Non introdurre
  runtime incorporati fuori supporto o dipendenze da OpenSSL obsoleto.
- Verificare dipendenze transitive/native e compatibilità effettiva: il numero
  di versione della libreria principale non è una prova sufficiente.
- Non dichiarare superati test, qualificazioni o verifiche di sicurezza non
  eseguiti. Esplicitare costi, licenze, limiti e piattaforme non provate.
- In produzione richiedere una licenza valida di Aspose.Email per .NET e non
  introdurre opzioni CLI che aggirino la verifica o usino la valutazione.
- Bloccare le dipendenze e verificare anche quelle transitive. Validazione:
  `dotnet restore PstExporter.slnx --locked-mode`,
  `dotnet format PstExporter.slnx --verify-no-changes --no-restore`,
  `dotnet run --project tests/PstExporter.Tests -c Release`.
  Il runner è un eseguibile: `dotnet test` non esegue questi test.

## Dati sensibili e osservabilità

- Preferire autorizzazioni di sola lettura e connessioni cifrate con verifica
  dei certificati.
- Non trasferire messaggi o credenziali a servizi esterni di conversione.
- Non inserire token, password, licenze o dati delle caselle nel repository.
- Usare dati sintetici nei test; l'accesso a caselle reali richiede autorizzazione
  esplicita.
- Proteggere output, temporanei, checkpoint e log con permessi restrittivi.
- Mostrare progresso periodico su `stderr`, anche durante attese, e distinguere
  attesa da avanzamento effettivo.
- Prevedere `--verbose` e `--quiet`; gli errori non devono essere soppressi da
  `--quiet`. Riservare `stdout` ai risultati.
- Non scrivere nei log credenziali, contenuti, oggetti o metadati sensibili delle
  email; sanitizzare anche gli errori delle dipendenze e dei provider.
- Verificare integrità, limite dimensionale, assenza di sovrascritture e
  comportamento in caso di interruzione prima di dichiarare riuscita un'export.

## Revisioni e commit

Utilizzare **Conventional Commits** per i nuovi commit:

```text
<type>[optional scope]: <description>
```

Tipi usuali: `feat`, `fix`, `docs`, `refactor`, `perf`, `test`, `build`, `ci`,
`chore`. Usare `!` e/o il footer `BREAKING CHANGE:` quando una revisione introduce
incompatibilità, descrivendo la migrazione necessaria.

Esempi:

```text
docs(plan): document the supported-runtime refactor
feat(cli): report export progress on stderr
fix(storage): prevent overwriting existing PST files
refactor(storage): separate acquisition from PST publication
```

Creare commit soltanto quando richiesto. Non riscrivere i commit precedenti
senza autorizzazione e includere soltanto il perimetro richiesto dall'utente.
