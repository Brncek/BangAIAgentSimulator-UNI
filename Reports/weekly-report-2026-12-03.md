# Týždenná správa

**Obdobie:** 30. novembra – 3. decembra 2026  
**Stav správy:** 3. decembra 2026  
**Projekt:** BangAIAgentSimulator-UNI

Počas týždňa som pripravil automatické vytváranie tréningového poolu, doplnil jeho ovládanie do GUI a porovnal štyri spôsoby prípravy agentov: tréning proti Scripted, tréning od nuly proti širšiemu poolu, tréning od nuly proti pevnej zostave a pokračovanie tréningu už pripravených modelov proti celému poolu. Výsledkom je spoločná sada **30 uložených agentov** a ich evaluation rebríček podľa Overall Elo.

## 1. Automatická príprava poolu

Pridal som samostatný console project **BangSimulatorTraining** a skript **Train-AgentPool.ps1**, aby sa po väčšej zmene simulátora dala nová sada modelov vytvoriť jedným spustením. Predvolený počet som nastavil na **3000 hier na jedného agenta**.

Základná príprava prebieha v dvoch etapách:

| Etapa | Sheriff | Deputy | Bandit | Renegade | Spôsob tréningu |
|---|---:|---:|---:|---:|---|
| Prvá | 2 | 2 | 4 | 2 | Od nuly proti štyrom Scripted účastníkom |
| Druhá | 1 | 1 | 2 | 1 | Od nuly proti modelom z prvej etapy |

Takto vznikne **15 modelov za 45 000 tréningových hier**. V druhej etape sa staršie modely používajú ako zmrazení súperi v **Eval mode**; ich váhy sa nemenia. Nový agent sa v tejto etape pôvodne učil od nuly, teda nešlo o pokračovanie tréningu modelu z prvej etapy.

Každá hra má presne päť účastníkov: **Sheriff, Deputy, dvaja Bandits a Renegade**. Trénuje sa jeden agent a ostatní štyria dopĺňajú zostavu podľa požadovaných rolí. V každom zápase sa môžu vybrať iné uložené modely, pričom jeden checkpoint nemôže obsadiť dve miesta v tej istej hre.

Každý beh vytvára novú výstupnú zložku. Ukladajú sa finálne modely, konfigurácia, seeds, priebeh a kontrolné súčty checkpointov. Priebeh sa vypisuje každých **250 hier**. Zápasy majú limit 5000 akcií, aby sa neukončená hra nezablokovala na neurčitý čas; prekročenia sa evidujú samostatne a nezapočítavajú sa do Elo.

Opravil som aj zastavenie druhého kroku v PowerShell: bežné hlásenie `PYAGENT STARTED` sa posielalo do chybového výstupu a pri nastavení `ErrorActionPreference = Stop` prerušilo skript. Bežné hlásenia teraz používajú štandardný výstup. Parameter **SourcePool** umožňuje prevziať desať dokončených modelov prvej etapy do nového behu a dokončiť druhú etapu bez opakovania ich tréningu. Historické Elo nezaznamenaných zápasov sa pritom spätne nevytvára.

## 2. Rozšírenie GUI

Ranking som presunul z ovládacieho panela do horného menu **Agents** a doplnil dve tréningové okná:

| Položka menu | Funkcia |
|---|---|
| **Ranking...** | Samostatné evaluation hodnotenie uložených modelov |
| **Create agent pool...** | Automatická príprava základných 15 modelov |
| **Train with pool...** | Tréning vybraného agenta proti používateľom zostavenému poolu |

Pri vytváraní poolu sa dá nastaviť Python executable, výstupná zložka, počet hier a seed. Okno zobrazuje log, priebežný Overall Elo a umožňuje tréning zrušiť.

V **Train with pool** sa dá načítať existujúci `.pth` model alebo začať od nuly, vybrať rolu, označiť konkrétnych súperov a nastaviť počet hier aj počet nezávislých behov. Každý takýto beh začína z rovnakého zvoleného vstupného modelu, prípadne z nových váh, a uloží samostatný výsledok. Python modely sa načítavajú pre ďalšie použitie v danom procese, nie znova pred každou hrou.

Podporovaný algoritmus je **PPO s Python backendom**. Označenia PPO a Python tu nepredstavujú dva rôzne algoritmy: PPO určuje spôsob učenia a Python jeho implementáciu.

### Výber súperov

- **Uniform random:** každý dostupný model potrebnej roly má rovnakú pravdepodobnosť výberu.
- **Close Elo priority:** 20 % výberov je rovnomerne náhodných a 80 % uprednostňuje modely s bližším aktuálnym Elo. V tejto druhej časti má model váhu `exp(−|Elo_súpera − Elo_agenta| / 200)`. Každý označený súper potrebnej roly si tak zachováva nenulovú šancu účasti.

V zdokumentovaných experimentoch som používal náhodný výber podľa rolí. Výber s prioritou blízkeho Elo je implementovaná možnosť GUI; tieto výsledky nepredstavujú jeho samostatné experimentálne overenie.

## 3. Overall Elo počas tréningu

Doplnil som aktualizovanie **Overall Elo všetkých účastníkov po každom dokončenom zápase**, vrátane zmrazených modelov a baseline agentov. Agent z prvej etapy teda získava ďalšie výsledky aj vtedy, keď v druhej etape vystupuje ako súper. Jeho rating sa mení, ale váhy modelu zostávajú v Eval mode rovnaké.

Výpočet používa spoločnú implementáciu **FactionElo**, počiatočný rating **1500** a faktor **K = 32**. Pracuje s tromi frakciami: Sheriff s Deputy, dvojica Bandits a samostatný Renegade. Sila frakcie vychádza z priemerného Elo jej členov; očakávané podiely víťazstiev sa určujú z ratingov všetkých frakcií a zmena ratingu sa rozdelí medzi členov príslušného tímu.

V okne pool tréningu sa tabuľka obnovuje pri uložení priebehu, spravidla každých 250 hier. Výsledky sa ukladajú do **pool.json** a **overall-elo.csv**. Na výpočet priebežného Elo netreba hrať ďalšie zápasy.

Tréningový rating však obsahuje výsledky priebežne sa meniacej politiky. Neopisuje výlučne finálny uložený model. Navyše ratingy zo samostatných tréningových sessions nevytvárajú jeden spoločný rebríček. Preto som finálne modely porovnal aj v spoločnom evaluation behu.

## 4. Porovnávané tréningové prístupy

| Skupina v názve súboru | Počet modelov | Východiskové váhy | Súperi pri tréningu | Hry na model |
|---|---:|---|---|---:|
| `_scripted_` | 10 | Nové | Scripted | 3000 |
| `_fullpool_` | 5 | Nové | Celý pool 10 modelov z prvej etapy | 3000 |
| `_fixed5_` | 5 | Nové | Pevná zostava z prvej etapy | 3000 |
| `_finetuned_fullpool_` | 10 | Príslušný `_scripted_` model | Zmrazený pool všetkých pôvodných 20 modelov | 3000 navyše, spolu 6000 |

### 4.1 Základný tréning proti Scripted

Pripravil som dva modely Sheriff, dva Deputy, štyri Bandit a dva Renegade. Táto skupina tvorila základ na prípravu súperov aj na následné dotrénovanie.

### 4.2 Tréning od nuly proti celému prvému poolu

Pripravil som jedného Sheriff, jedného Deputy, dvoch Bandits a jedného Renegade. Pred každou hrou sa vyberali súperi príslušných rolí zo všetkých desiatich základných modelov. Cieľom bolo porovnať učenie proti viacerým natrénovaným stratégiám s učením proti Scripted správaniu.

### 4.3 Tréning od nuly proti pevnej päťčlennej zostave

Použil som zostavu `sheriff_scripted_01`, `deputy_scripted_01`, `bandit_scripted_01`, `bandit_scripted_02` a `renegade_scripted_01`. Nový agent nahradil zodpovedajúce miesto a hral proti zvyšným štyrom. Napríklad prvý nový Bandit hral s pôvodným `bandit_scripted_02`, zatiaľ čo druhý s `bandit_scripted_01`.

Vzniklo ďalších päť modelov s rovnakým rozpočtom 3000 hier na model. Seeds nových agentov zodpovedali ich náprotivkom v skupine `_fullpool_`. Zhodoval sa aj kód simulátora a PPO. Odlišný výber súperov však menil priebeh hier, takže nešlo o identické zápasy s rovnakým výsledným rozdelením náhodných udalostí.

### 4.4 Pokračovanie tréningu Scripted-trained modelov

V prvom spoločnom hodnotení 20 modelov obsadili prvých päť miest agenti zo skupiny `_scripted_`. Samotný tréning od nuly proti natrénovaným súperom teda v tomto behu nepriniesol lepšie výsledky než základný tréning proti Scripted. Na tomto základe som pripravil ďalší experiment: zachovať naučené váhy základných modelov a pokračovať v ich tréningu proti širšiemu poolu.

Načítal som všetkých desať `_scripted_` modelov a každému pridal **3000 hier proti zmrazenej kópii všetkých pôvodných 20 agentov**. Nové výsledky sa počas tohto experimentu nepridávali medzi súperov. Pri pokračovaní sa načítavali váhy politiky; checkpointy neobsahujú stav optimizéra, preto sa optimizér vytvoril nanovo.

Pri uložení som overil kontrolné súčty a skutočnú zmenu parametrov voči rodičovskému modelu. Skontroloval som aj zhodu rozmerov sietí a konečné číselné hodnoty váh. Všetky desať dotrénovacích behov sa dokončilo bez prekročenia limitu akcií.

![Prvé spoločné hodnotenie 20 agentov](assets/2026-12-03/overall-elo-20-agents.png)

## 5. Spoločné hodnotenie 30 modelov

Všetky skupiny som zhromaždil v jednej zložke **all-agents-20261203-000629758**. Pôvodné modely zostali zachované a nové verzie majú odlíšené názvy.

Výsledky nasledujúcej analýzy pochádzajú z jedného spoločného evaluation rebríčka **Overall Elo** na priložených dvoch záberoch. Každý agent má **1580 až 1741 účastí**, spolu **50 000 účastí hráčov**. Pri piatich hodnotených hráčoch v zápase to zodpovedá **10 000 zápasom**. Vo všetkých 30 riadkoch je počet remíz nulový. Zábery nezachytávajú nastavenie opponent pool ani seed evaluation behu.

### 5.1 Najvyššie umiestnení agenti

| Poradie | Model | Elo | Win rate |
|---:|---|---:|---:|
| 1 | bandit_finetuned_fullpool_01.pth | 1765 | 54,2 % |
| 2 | sheriff_scripted_02.pth | 1696 | 54,4 % |
| 3 | deputy_finetuned_fullpool_02.pth | 1668 | 48,4 % |
| 4 | sheriff_scripted_01.pth | 1665 | 47,8 % |
| 5 | bandit_scripted_04.pth | 1641 | 53,6 % |

V prvej desiatke bolo päť dotrénovaných modelov, štyri základné Scripted-trained modely a jeden model trénovaný od nuly proti širšiemu poolu. Porovnávané tréningové skupiny obsahujú rozdielne počty agentov, preto samotný počet umiestnení nepostačuje na porovnanie metód.

### 5.2 Porovnanie skupín v rámci rovnakých rolí

V bunkách je **priemerné Elo / súhrnný win rate**. Elo je aritmetický priemer modelov danej skupiny a roly; win rate je súčet ich výhier delený súčtom účastí. Nie je to priemer zaokrúhlených percent zo screenshotu.

| Rola | Scripted | Full pool od nuly | Fixed five od nuly | Scripted → full pool |
|---|---:|---:|---:|---:|
| Sheriff | 1680,5 / 51,1 % | 1631 / 46,5 % | 1568 / 45,8 % | 1483 / 40,1 % |
| Deputy | 1603,5 / 46,5 % | 1553 / 43,9 % | 1546 / 42,9 % | 1609,5 / 47,7 % |
| Bandit | 1590,5 / 50,3 % | 1540 / 44,1 % | 1438 / 44,4 % | 1656,5 / 52,7 % |
| Renegade | 1278,5 / 7,3 % | 1059 / 3,0 % | 1065 / 3,8 % | 1162,5 / 4,4 % |

**Sheriff:** najlepšie dopadli základné modely proti Scripted. Doúčanie znížilo Elo aj win rate oboch rodičovských modelov. Vyšší počet tréningových hier teda v tejto role automaticky nepriniesol vyšší výkon.

**Deputy:** priemer po dotrénovaní mierne vzrástol, ale jednotlivé verzie sa vyvíjali opačne. Druhá verzia získala 70 Elo, prvá stratila 58. Skupinový priemer preto zakrýva rozdiel medzi konkrétnymi modelmi.

**Bandit:** dotrénovanie malo najlepší skupinový výsledok a vytvorilo aj víťaza celého rebríčka. Zlepšili sa však iba dve zo štyroch verzií podľa Elo, jedna zostala na rovnakej zobrazenej hodnote a jedna klesla. Modely Fixed five mali v tejto role najnižšie priemerné Elo, hoci ich súhrnný win rate bol mierne vyšší než pri skupine Full pool od nuly.

**Renegade:** základné modely zostali lepšie než ich dotrénované verzie aj než nové modely trénované proti uloženým súperom. Všetky Renegade modely sa umiestnili na posledných šiestich miestach. Táto rola má samostatné a odlišné podmienky víťazstva, preto jej nízky win rate nemožno priamo porovnávať s tímovými rolami ako rovnakú mieru kvality učenia.

### 5.3 Priame porovnanie dotrénovanej verzie s rodičovskou

Oba modely v každom páre boli hodnotené v tom istom 30-agentovom behu. Kladné Δ Elo znamená vyšší rating dotrénovanej verzie. Rozdiely sa počítajú zo zobrazených zaokrúhlených ratingov.

| Pár modelov | Pôvodné Elo | Elo po dotrénovaní | Δ Elo |
|---|---:|---:|---:|
| Sheriff 01 | 1665 | 1471 | −194 |
| Sheriff 02 | 1696 | 1495 | −201 |
| Deputy 01 | 1609 | 1551 | −58 |
| Deputy 02 | 1598 | 1668 | +70 |
| Bandit 01 | 1527 | 1765 | +238 |
| Bandit 02 | 1610 | 1610 | 0 |
| Bandit 03 | 1584 | 1639 | +55 |
| Bandit 04 | 1641 | 1612 | −29 |
| Renegade 01 | 1209 | 1082 | −127 |
| Renegade 02 | 1348 | 1243 | −105 |

Z desiatich dotrénovaných modelov dosiahli tri vyššie Elo, jeden rovnaké zobrazené Elo a šesť nižšie. Najväčší nárast mal **Bandit 01 (+238 Elo)**. Najväčší pokles mal **Sheriff 02 (−201 Elo)**.

### 5.4 Interpretácia výsledkov

Pri rozpočte **3000 hier od nuly** dosiahol širší pool vyššie priemerné Elo než pevná zostava pri Sheriff, Deputy a Bandit. Pri Renegade bol rozdiel malý a v prospech pevnej zostavy. Základné Scripted-trained modely však mali vyššie priemerné Elo vo všetkých štyroch rolách než obe skupiny učené od nuly proti uloženým modelom.

Výsledky sú zlučiteľné s tým, že učenie od nuly proti natrénovaným súperom je pri tomto rozpočte náročnejšie. Samotný rebríček však nepotvrdzuje príčinu: nebol meraný napríklad vývoj schopností alebo kvalita tréningového signálu pri rovnakých kontrolovaných podmienkach.

Pokračovanie zo základného modelu pomohlo najmä niektorým Bandits a druhému Deputy. Pri Sheriff a Renegade sa v tomto behu prejavil pokles. Možným vysvetlením je prispôsobenie sa konkrétnemu tréningovému poolu alebo zmena už naučeného správania, ale tieto mechanizmy neboli samostatne overené.

**Doúčanie preto v tomto experimente nebolo univerzálnym zlepšením.** Vytvorilo najlepšieho jednotlivého agenta, ale väčšina dotrénovaných verzií mala nižšie Elo než jej rodičovský model.
