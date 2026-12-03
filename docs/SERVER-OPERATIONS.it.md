# DMT 0.3 — gestione e acquisizione sul server

Questo è un candidato di sviluppo Windows x64. I test sintetici non sostituiscono il collaudo dell'aggiornamento, dei servizi e dei permessi SMB sul server reale. Nessun componente viene installato sui PC inventariati.

## Tre componenti sul solo host DMT

| Servizio | Identità iniziale | Funzione |
| --- | --- | --- |
| `DMT` | LocalService | Query dell'inventario SQLite |
| `DMT.Control` | LocalSystem | Pannello Admin autenticato, gestione dei soli servizi DMT, configurazione, password e Caddy HTTPS |
| `DMT.Acquisition` | NetworkService | Importazione/archiviazione e pianificazione, indipendenti dalle sessioni interattive |

Il pannello Admin e HTTPS rimangono attivi quando si arresta il servizio inventario. L'acquisizione può continuare mentre l'app Windows è chiusa o nessun utente è connesso. Per arrestare l'intera installazione, un amministratore Windows può gestire i tre servizi da Servizi Windows. Non sono previsti comandi remoti arbitrari nel pannello.

Il profilo resta **solo locale**: Caddy e i backend sono associati al loopback; non si aprono porte LAN o regole firewall. LAN, certificati aziendali e ruoli multiutente richiedono una tranche separata. Il servizio di controllo è privilegiato: accesso autenticato, cookie sicuri, CSRF sulle modifiche e controlli di proprietà delle risorse restano necessari. Le chiavi di autenticazione e il file delle credenziali non sono scrivibili dal servizio acquisizione.

## Identità e permessi della share

Usare un percorso UNC, non `M:`: una lettera mappata nella sessione dell'utente non è un'identità di accesso del servizio.

NetworkService presenta ai server remoti le credenziali del computer. Su un host membro del dominio, assegnare all'account computer del server DMT i permessi necessari, sia sulla condivisione sia su NTFS. Servono lettura, creazione, scrittura, rinomina e rimozione dei report verificati nelle cartelle di raccolta/archivio/conflitti. Nessuna password di dominio viene raccolta dal browser. [Documentazione Microsoft](https://learn.microsoft.com/windows/win32/services/networkservice-account).

Per un server definitivo si può configurare un account di servizio dedicato o gMSA tramite l'amministrazione Windows. Occorre assegnargli anche lettura del programma/configurazione DMT e modifica delle cartelle del database, `jobs` e dei registri; non concedergli accesso alle credenziali DMT o alle chiavi HTTPS/autenticazione. Configurare l'identità in Servizi Windows, mantenendo la gestione delle credenziali nel sistema operativo. Un successivo aggiornamento DMT conserva l'identità già assegnata ai servizi. [Account di servizio Windows](https://learn.microsoft.com/windows-server/identity/ad-ds/manage/understand-service-accounts).

L'identità effettiva e gli eventuali errori sono visibili nell'Admin. Se il servizio non può leggere la share, la richiesta deve risultare fallita, non completata. I test di sviluppo usano cartelle sintetiche: non dimostrano i permessi della share aziendale.

## Manuale e pianificata

- App Windows e Admin web utilizzano la stessa configurazione protetta e la stessa coda.
- **Acquisisci adesso** accoda una richiesta, non annuncia un'importazione già conclusa. Più clic durante la stessa richiesta vengono unificati.
- La pianificazione è eseguita dal servizio acquisizione: non dipende da un utente connesso e non crea un'attività di Utilità di pianificazione.
- È disponibile un orario giornaliero nel fuso orario del server, mostrato nel pannello. Una nuova attivazione parte dalla prossima scadenza; dopo un periodo di arresto viene recuperata l'ultima scadenza utile, acquisendo tutti i JSON ancora disponibili.
- Un errore tecnico della raccolta pianificata viene riprovato dopo 15 minuti. File rifiutati/conflitti restano segnalati; non vengono dichiarati acquisiti per forzare il completamento.
- Un lock del database impedisce due acquisizioni contemporanee, anche se avviate da processi differenti.

L'accesso, l'importazione, la verifica dell'archivio esistente, gli spostamenti, i conflitti e la compressione sono fasi distinte. La verifica SMB può richiedere minuti; il contatore dei file controllati non equivale al numero già archiviato.

## Evidenze e riconoscimento degli arresti

Le nuove esecuzioni salvano `status.json`, `events.jsonl`, piano, giornali e risultato sotto `Acquisitions`, accanto al database operativo. Lo stato viene aggiornato periodicamente anche prima di `result.json`; gli errori prima della fine sono registrati. Il pannello distingue in corso, completata, parziale, fallita e interrotta. PID e ora di avvio impediscono di scambiare un PID riutilizzato per il processo originario.

Gli esiti delle singole richieste e l'identità/attività del servizio sono sotto `%ProgramData%\DMT\jobs`. Una richiesta interrotta non viene trasformata in un successo; un risultato già completato rimane completato dopo un arresto fra salvataggio e pulizia della coda.

Le vecchie esecuzioni dell'app 0.2 restano nella precedente cartella `%LOCALAPPDATA%\DMT\Acquisitions`; non vengono cancellate o convertite retroattivamente. `result.json` assente in una versione precedente non dimostra un errore: il primo collaudo fisico ha confermato che la verifica era ancora in corso e poi l'archiviazione è riuscita.

Le chiamate filesystem/SMB sincrone non hanno ancora un timeout universale. Lo stato continuo migliora la diagnosi, non garantisce l'interruzione immediata di un I/O di rete bloccato. In caso di spazio disco esaurito o registri non scrivibili, verificare anche gli eventi Windows.

## Aggiornare un'installazione 0.2

Prima dell'aggiornamento, `scripts/Backup-DmtInstallation.ps1` consente un backup online del database configurato, tramite l'API di backup SQLite di Windows. Si esegue in PowerShell elevata su Windows 10/11, senza installare Python o .NET e senza fermare il servizio. Il sorgente viene aperto in sola lettura, i commit presenti nel WAL vengono inclusi e la copia viene verificata con `integrity_check`, `foreign_key_check`, versione schema e conteggi. Non copiare il solo `.sqlite` mentre e' in uso. Riferimento: [SQLite Online Backup API](https://www.sqlite.org/backup.html).

Ogni esecuzione crea una cartella nuova in `%ProgramData%\DMT\Backups\before-upgrade-*`, accessibile solo a SYSTEM e amministratori. Contiene `inventory.sqlite`, configurazione, certificati/chiavi disponibili e `backup-result.json` con SHA-256 e conteggi. Non contiene una copia dei programmi installati (questa e' creata dall'aggiornamento). Non modificare le impostazioni durante la copia; le altre acquisizioni possono proseguire. Un errore lascia una copia esplicitamente non verificata con `backup-failed.json`. Non viene mai sovrascritto un backup precedente. La copia contiene dati e segreti aziendali: non pubblicarla su GitHub e conservarne una copia privata fuori dal PC prima di interventi importanti.

Il test automatico verifica la parte SQLite con un WAL sintetico aperto, sia in Windows PowerShell 5.1 sia in PowerShell 7: include i commit nel WAL senza cambiare bytes del database sorgente/WAL ne' lo schema. La verifica dei permessi e la copia dell'installazione reale restano da confermare sul pilota.

1. Scaricare il pacchetto ufficiale, verificarne SHA-256 ed estrarlo in una nuova cartella locale. I candidati non sono ancora firmati.
2. Attendere la fine dell'acquisizione e chiudere la finestra **Gestisci DMT** installata, così i suoi file possono essere aggiornati. Conservare i dati e la configurazione esistenti.
3. Avviare il nuovo `DMT-Setup.exe` e scegliere **Aggiorna installazione**. Non ripetere la prima installazione sopra quella esistente.
4. Il processo elevato verifica proprietà/manifest e pacchetto, esclude acquisizioni concorrenti, arresta i componenti gestiti e crea un backup SQLite coerente e una copia privata dei programmi/configurazioni sotto `%ProgramData%\DMT\Backups`.
5. Conserva database/percorso, password, porta, certificato e identità di servizio preesistenti; installa i componenti mancanti e verifica HTTPS prima di avviare l'acquisizione. Può essere richiesto un nuovo login per le nuove chiavi di sessione.
6. Verificare login, inventario/storico, identità del worker, una richiesta manuale, un ciclo pianificato senza sessione utente e il pannello Admin con inventario fermo. Non dichiarare concluso il collaudo da una sola compilazione.

Il candidato garanzie introduce lo schema SQLite 2, con migrazione transazionale dallo schema 1; vedere [Garanzie Dell](WARRANTIES.it.md). A parità di schema, il ripristino dopo errore tenta di ripristinare programmi/configurazione e riavviare i precedenti servizi; non sovrascrive il database con una copia più vecchia, per non perdere report eventualmente accettati. Il backup del database rimane disponibile per un recupero amministrativo. Errori di Windows, file in uso o permessi possono impedire un rollback completo: leggere il log e conservare il backup. Non esiste ancora un disinstallatore completo.

## Verifica delle nuove release

App e Admin interrogano `Kraugh/DMT` su GitHub. Il controllo automatico è giornaliero e disattivabile. Il canale predefinito esclude draft e prerelease; l'amministratore può scegliere esplicitamente le anteprime. Si propongono solo versioni successive, con collegamenti canonici al repository; gli asset riconosciuti devono avere un digest SHA-256 valido. Non vengono inviati report, nomi macchina, inventari o credenziali: la richiesta contiene solo il normale identificativo/versione del client.

Il controllo propone la release da scaricare; **non installa autonomamente codice scaricato**. Dopo il download si usa l'aggiornamento dell'app descritto sopra. Un errore o timeout GitHub non deve arrestare il pannello Admin. Kraugh.it può rimandare alle stesse release; non è stato inventato un endpoint di aggiornamento del sito.

## BIOS e driver: nessun agente obbligatorio

La preferenza corrente è usare PowerShell/WinRM esistente o una funzione di MT progettata nel suo progetto. **Prepara verifica PowerShell** scarica solo uno script di lettura: hardware/UUID/seriale, BIOS, GPU, stato BitLocker senza chiavi di recupero, alimentazione e presenza/firma di Dell Command Update. Va eseguito dal PC amministrativo usando l'identità di dominio esistente; comprende `Set-Clipboard`/`Get-Clipboard`.

Il pulsante non invia un update, non installa agenti, non cambia policy MT/WinRM/firewall e non riavvia dispositivi. Il candidato del report non sostituisce la verifica attuale del produttore. Pacchetto applicabile, preflight, contatto con l'utente, gestione di BitLocker/alimentazione e collaudo del pilota restano necessari prima di implementare l'esecuzione. DMT non invierà un proprio riavvio; il comportamento del flasher del produttore va verificato separatamente.

Se lo schema è già migrato, il rollback ai vecchi eseguibili viene fermato per evitare incompatibilità. Database corrente e backup precedente restano disponibili per recupero amministrativo; questo caso richiede ancora collaudo sul pilota.

## Arresto durante gli aggiornamenti (preview.2)

Prima di fermare i componenti, l'installer salva i tipi di avvio dei servizi gestiti in `service-start-modes.json` nel backup privato, poi li configura temporaneamente Disabled. Questo impedisce a un riavvio SCM gia' accodato di riaprire i file durante la sostituzione. Aspetta anche che i file del programma siano apribili in esclusiva. Dopo la sostituzione ripristina i tipi di avvio (incluso automatico ritardato); una configurazione originariamente Disabled viene resa avviabile soltanto per la verifica e poi riportata a Disabled. Non modifica identita' o credenziali di dominio.

Se il processo elevato viene terminato brutalmente, il ripristino dei tipi di avvio puo' non essere eseguito: il JSON nel backup permette il recupero amministrativo. Non riavviare indiscriminatamente servizi dopo una migrazione fallita. Windows non consente di annullare direttamente una richiesta di riavvio SCM gia' accodata: richiede la disabilitazione del servizio. [Documentazione Microsoft](https://learn.microsoft.com/windows/win32/api/winsvc/nf-winsvc-changeserviceconfig2w).
