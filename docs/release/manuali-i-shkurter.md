# DentalLab — Manual i shkurtër për përdoruesit

Versioni 1.0.0 (draft për UAT). Ky manual përshkruan përdorimin e përditshëm. Instalimi, backup-i dhe rikuperimi
janë në runbook-et për administratorin (`docs/runbooks/`).

## 1. Hyrja

- Hapni në shfletues adresën e laboratorit (për shembull `https://dentallab.lan`). Shfletuesi nuk duhet të
  shfaqë paralajmërim certifikate; nëse e shfaq, njoftoni administratorin dhe mos vazhdoni.
- Hyni me emrin e përdoruesit dhe fjalëkalimin. Herën e parë, ose kur administratori e kërkon, sistemi ju kërkon
  të ndryshoni fjalëkalimin.
- Programi punon pa internet, për sa kohë serveri dhe rrjeti lokal (LAN) janë në punë.
- Menuja tregon vetëm pjesët që lejon roli juaj. Nëse ju mungon një veprim, kërkojini administratorit
  permission-in përkatës; çmimet, kostot dhe balancat shfaqen vetëm me permission.

## 2. Rrjedha kryesore

```
Preventiv (opsional) → Porosi → Gati / Dorëzuar → Faturë → Pagesë
```

### Klientët dhe katalogu
- **Klientët:** klienti i faturimit (klinikë ose dentist), me dentistët e tij si kontakte. Klienti me histori nuk
  fshihet, çaktivizohet.
- **Katalogu:** produktet me çmimin standard në ALL dhe/ose EUR; çmimet e veçanta për klientë. Një çmim që mungon
  nuk është zero: dokumenti nuk mund të çmohet pa të.

### Preventivët
- Krijoni draftin, kontrolloni rreshtat dhe totalin, pastaj **Lëshoni**: merr numrin `QUO-VVVV-NNNNN` dhe PDF-në.
- Preventivi i lëshuar konvertohet një herë të vetme në porosi, me të njëjtat çmime.

### Porositë
- Statuset: **Në pritje → Në punim → Gati → Dorëzuar**, ose **Anuluar** (me arsye). Rihapja e një porosie të
  dorëzuar kërkon permission dhe arsye.
- Dhëmbët zgjidhen sipas FDI; sasia është numër i plotë. Referenca e pacientit: vetëm inicialet ose kodi i
  klinikës, kurrë emër i plotë.
- Skedarët e bashkangjitur (foto, PDF, skanime) ruhen në server; heqja është logjike, skedari nuk fshihet.
- Porosia e faturuar lejon vetëm kalimin **Gati → Dorëzuar**; ndryshimet e tjera kërkojnë anulimin e faturës.

### Faturat
- **Individuale** (një porosi), **e përmbledhur** (disa porosi të të njëjtit klient dhe monedhë) ose **direkte**
  (pa porosi). Lëshimi jep numrin `INV-VVVV-NNNNN` dhe PDF-në.
- Nëse sistemi njofton se të dhënat e faturimit kanë ndryshuar, rifreskoni porositë, kontrollojini dhe lëshoni
  përsëri; sistemi nuk e bën vetë.
- Fatura e lëshuar nuk ndryshohet dhe nuk fshihet. Anulimi kërkon arsye dhe nuk lejohet kur ka pagesa aktive.
- **PDF-të janë dokumente jofiskale.**

### Pagesat
- Pagesa regjistrohet në monedhën e faturës dhe shpërndahet në një ose më shumë fatura të të njëjtit klient.
  Nuk lejohen mbipagesa, parapagime ose kredi.
- Gabimi korrigjohet me **kthim (reversal)** të pagesës, jo me fshirje.
- Statusi i faturës (E papaguar / Pjesërisht e paguar / E paguar) llogaritet nga pagesat.

### ALL dhe EUR
- Çdo dokument ka një monedhë. Shumat në ALL dhe EUR nuk konvertohen dhe nuk mblidhen kurrë bashkë.

## 3. Inventari
- Materialet, furnitorët dhe lotet; lëvizjet: hyrje, dalje (opsionalisht për një porosi), rregullim. Stoku
  llogaritet nga lëvizjet dhe nuk lejohet negativ. Gabimi korrigjohet me lëvizje të re.
- Nën minimumin dhe lotet e skaduara janë vetëm tregues.

## 4. Kur diçka nuk shkon
- **"Dikush tjetër e ka ndryshuar"** (konflikt): rifreskoni faqen dhe përsëritni ndryshimin.
- **Rezultat i pasigurt gjatë lëshimit ose pagesës** (p.sh. rrjeti ra): përdorni butonin e provës përsëri që
  ofron faqja; mos krijoni dokument të ri derisa të kontrolloni listën.
- **PDF-ja nuk është gati:** provoni pas pak; dokumenti mbetet i vlefshëm.
- **Njoftim për backup-in** (vetëm për administratorët): ndiqni `docs/runbooks/t34-backup-and-restore.md`,
  seksioni 4.

## 5. Për administratorin
- Përdoruesit kanë një rol; rolet kanë permissions. Administratori i fundit nuk mund të hiqet.
- Konfigurimet: të dhënat e laboratorit, llogaritë bankare, logo, printimi i referencës së pacientit.
- Auditimi tregon ndryshimet kritike (pa çmime ose kosto pa permission).
