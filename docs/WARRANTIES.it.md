# Garanzie Dell

La sezione **Garanzie Dell** riguarda la copertura contrattuale hardware, non la fine del supporto del sistema operativo o del modello. DMT non deduce scadenze dalla data del BIOS, dalla prima raccolta MT o dall'età del PC. MT non viene modificato e i JSON originali restano invariati.

## Consultazione

La dashboard mostra un collegamento e un contatore delle coperture scadute o in scadenza entro 90 giorni, escludendo dal contatore le macchine contrassegnate come dismesse. La pagina dedicata elenca i dispositivi Dell dell'inventario corrente, con ricerca per computer/Service Tag, data dell'ultima raccolta, fonte e data di verifica. L'inventario corrente non dimostra che un PC sia acceso o ancora in uso: la decisione di dismissione è gestionale.

Le fasce sono esclusive: scaduta, da 0 a 30 giorni, da 31 a 60, da 61 a 90, oltre 90 giorni, copertura futura e dato sconosciuto. La data finale è inclusiva. Le verifiche più vecchie di 30 giorni sono segnalate separatamente: una copertura derivata da una vecchia verifica può essere stata estesa nel frattempo.

Ogni verifica contiene l'intero insieme delle coperture del Service Tag. I servizi sono classificati esplicitamente come `hardware`, `accidental` oppure `other`. Solo i periodi hardware determinano la scadenza principale; periodi sovrapposti o contigui possono estenderla. Un intervallo senza copertura non viene colmato automaticamente. Tutti i singoli servizi rimangono consultabili.

Una fonte che non riporta coperture non dimostra una specifica data di scadenza: DMT conserva la verifica e lascia la data sconosciuta. Non usare una lista vuota per rappresentare un errore di accesso a Dell. Un aggiornamento fallito non deve cancellare l'ultima verifica valida.

## Acquisire le date reali

Il collegamento **Apri supporto Dell** apre il sito ufficiale con il Service Tag del dispositivo; l'apertura trasmette quel tag a Dell. Non apre connessioni ai PC. Il CSV dei Service Tag facilita un'eventuale richiesta al fornitore o una futura elaborazione autorizzata.

In assenza di TechDirect/API, verificare la copertura sul portale Dell o in un documento del fornitore, poi registrare nel pannello tutte le coperture con inizio/fine e una fonte riconoscibile. Non è stato implementato uno scraping del sito. La registrazione è disponibile solo nell'installazione autenticata con il servizio di gestione attivo; le anteprime di sviluppo consentono solo consultazione.

Dell documenta una Warranty Management API tramite iscrizione al servizio API di TechDirect e il tool Dell Command Warranty, che utilizza Service Tag ed esporta CSV. Disponibilità, requisiti e formato effettivo devono essere verificati prima di integrarli. Non sono stati configurati account, acquistati servizi o raccolte credenziali.

- [Dell: TechDirect e Warranty Management API](https://www.dell.com/support/contents/en-us/article/product-support/self-support-knowledgebase/technologies-and-tools/techdirect/self-dispatch-and-apis)
- [Dell Command Warranty](https://www.dell.com/support/kbdoc/en-us/000146749/dell-command-warranty)

## Importazione di verifiche

La pagina accetta un file JSON nel formato DMT seguente (massimo 1 MiB e 1.000 Service Tag). Questo **non è** il formato grezzo di un export Dell. Prima di importare una fonte occorre mapparne esplicitamente colonne, servizi, date e significato: un adattatore Dell automatico resta da realizzare su un export/schema ufficiale effettivo.

```json
[
  {
    "serviceTag": "TAG0001",
    "source": "Esportazione del fornitore verificata",
    "verifiedAt": "2026-12-03T10:00:00Z",
    "coverages": [
      {
        "kind": "hardware",
        "name": "Hardware support",
        "startDate": "2024-01-01",
        "endDate": "2027-01-01"
      }
    ]
  }
]
```

Le date di copertura sono `YYYY-MM-DD`; `verifiedAt` è un istante con fuso orario. La scadenza è calcolata secondo il giorno locale del server DMT. Il Service Tag è associato solo a un dispositivo Dell univoco nel tenant: nomi macchina non vengono usati per indovinare l'identità. Un tag sconosciuto/ambiguo, date non valide o un tag ripetuto rifiutano l'intero lotto senza salvataggi parziali. Reimportare la stessa verifica non duplica lo storico; una verifica più vecchia non sostituisce una più recente. Una correzione deve avere una data di verifica successiva, non falsificata.

La fonte è un testo di provenienza, non una certificazione automatica dell'autenticità del documento. L'importazione richiede autenticazione e token CSRF. Le chiavi API non fanno parte del file, del repository o degli export.

## Pianificare gli interventi

Le azioni sono: non definita, da valutare, estendere la copertura, sostituire/rottamare, dismessa. Non eseguono acquisti, estensioni, cancellazioni o operazioni remote. Rimangono associate al dispositivo anche dopo una nuova verifica della garanzia.

L'export CSV comprende stato, scadenza hardware, giorni residui, fonte, ultima verifica, indicazione di dato vecchio, decisione e ultima raccolta. Non sono ancora previsti avvisi email o acquisti automatici.

## Database e distribuzione

Le nuove tabelle sono nel database inventario: le copie coerenti dell'intero SQLite includono anche garanzie e decisioni. La migrazione transazionale dallo schema 1 allo schema 2 conserva inventario, storico e bytes dei JSON. Le vecchie versioni 0.2 non leggono lo schema 2: non avviarle sul database migrato.

Se l'aggiornamento dell'installer fallisce dopo la migrazione, il recupero automatico non rimette un vecchio eseguibile su uno schema nuovo: conserva database corrente, pacchetto aggiornato e backup precedente e segnala la necessità di recupero amministrativo. Il ripristino di un backup vecchio non deve perdere report successivi. Questo percorso richiede ancora un collaudo Windows sul pilota prima di distribuire il nuovo installer.

La funzionalità è nel candidato di sviluppo, non nel pacchetto 0.2 già installato. I test utilizzano esclusivamente coperture e dispositivi sintetici: non sono state ancora ottenute le scadenze dei dispositivi aziendali. L'integrazione automatica con una fonte reale è un lavoro aperto.
