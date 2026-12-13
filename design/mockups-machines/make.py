# Writes the static mockup pages next to this file. Only made-up data. Run: python3 -I make.py
import re, pathlib
here = pathlib.Path(__file__).resolve().parent
kit = "../../base/src/Base.Ui/Kit"
sprite = (here / kit / "icons.svg").read_text(encoding="utf-8")
sprite = re.sub(r"^<\?xml[^>]*>\s*", "", sprite)
sprite = re.sub(r"<svg\b", '<svg class="sprite" width="0" height="0" aria-hidden="true" focusable="false" style="position:absolute"', sprite, count=1)

def ic(n, cls=""):
    return f'<svg class="icon {cls}".strip() aria-hidden="true" focusable="false"><use href="#{n}"></use></svg>'.replace('.strip()', '')

def page(title, body, scheme_default="light"):
    return f'''<!doctype html>
<html lang="de">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{title}</title>
<link rel="stylesheet" href="{kit}/tokens.css">
<link rel="stylesheet" href="{kit}/kit.css">
<link rel="stylesheet" href="../../src/Files/Assets/app.css">
<link rel="stylesheet" href="../../src/Files/Pages/Explorer/FilesPage.css">
<script>document.documentElement.dataset.scheme = new URLSearchParams(location.search).get("s") || "{scheme_default}";</script>
</head>
<body>
{sprite}
{body}
</body>
</html>
'''

def shell(main, slot="", pill="", extra="", settings=False, explorer=False):
    gear = f'<a class="btn ghost icon-only top-gear wide-only" href="#" aria-label="Einstellungen" title="Einstellungen"{" aria-current=\"page\"" if settings else ""}>{ic("sliders")}</a><a class="btn ghost icon-only top-gear phone-only" href="#" aria-label="Einstellungen">{ic("sliders")}</a>'
    return f'''<div class="shell topbar">
<header class="shell-head top-bar">
<a class="head-brand" href="#"><span class="btile">{ic("folder")}</span><b>Files</b></a>
<div class="shell-title" aria-hidden="true"></div>
<div class="top-slot">{slot}</div>
<a class="btn ghost icon-only head-bell" href="#" aria-label="Benachrichtigungen">{ic("bell")}</a>
{gear}
<a class="person-button" href="#" aria-label="Konto"><span class="avatar">P</span></a>
<button class="btn ghost icon-only head-more" type="button" aria-label="Mehr" title="Mehr">{ic("more")}</button>
</header>
<div class="shell-body"><main class="shell-main" id="main" tabindex="-1">
{main}
</main></div>
{pill}
{extra}
</div>'''

def head(title, sub, back="#"):
    return f'<div class="page-head"><span class="page-back"><a class="btn ghost icon-only" href="{back}" aria-label="Zurück">{ic("left")}</a></span><div class="page-head-text"><h1 class="page-title">{title}</h1><p class="page-sub">{sub}</p></div></div>'

def pill_add(label):
    return f'<div class="pill"><div class="pill-act" role="region" aria-label="Aktionen"><a class="btn go pill-add" href="#">{ic("plus")}<span>{label}</span></a></div></div>'

def row(icon, name, meta, end):
    return f'<div class="row" tabindex="0"><div class="dot">{ic(icon, "ic sm")}</div><div class="g"><div class="rn">{name}</div><div class="rm">{meta}</div></div><div class="row-end">{end}</div></div>'

def row_menu():
    return (f'<a class="btn ghost icon-only wide-only" href="#" aria-label="Bearbeiten" title="Bearbeiten">{ic("edit")}</a>'
            f'<a class="btn ghost icon-only wide-only" href="#" aria-label="Entfernen" title="Entfernen">{ic("trash")}</a>'
            f'<button class="btn ghost icon-only phone-only" type="button" aria-label="Mehr" title="Mehr">{ic("more")}</button>')

# ---------- a: Settings > Rechner ----------
def machines(connected):
    if connected:
        card = f'''<section class="card pad stack"><h2 class="ct">Verbindung zu JulOS</h2>
<div class="row wrap"><div class="g"><div class="rn">Verbunden als Pia</div><div class="rm">Die Rechner aus JulOS stehen beim Hinzufügen zur Auswahl.</div></div><span class="badge ok">Verbunden</span><a class="btn ghost" href="#">Trennen</a></div></section>'''
        rows = (row("monitor", "Werkstatt-PC", "Aus JulOS · 192.0.2.10 · Port 22 · Login pia", row_menu())
                + row("database", "NAS", "192.0.2.20 · Port 22 · Login pia · Schlüsseldatei", row_menu()))
    else:
        card = f'''<section class="card pad stack"><h2 class="ct">Verbindung zu JulOS</h2>
<div class="row wrap"><div class="g"><div class="rn">Nicht verbunden</div><div class="rm">Mit JulOS kannst du deine Rechner aus einer Liste wählen. Ein NAS geht auch ohne JulOS, mit seiner Adresse.</div></div><span class="badge wait">Nicht verbunden</span><a class="btn" href="#">{ic("link")}<span>Mit JulOS verbinden</span></a></div></section>'''
        rows = row("database", "NAS", "192.0.2.20 · Port 22 · Login pia · Schlüsseldatei", row_menu())
    lst = f'<section class="card pad stack"><h2 class="ct">Meine Verbindungen</h2><p class="muted">Ordner auf diesen Rechnern erscheinen im Explorer unter „Computer“. Passwörter und Schlüssel liegen im Tresor von JulOS, nicht in Files.</p><div class="list lines">{rows}</div></section>'
    return head("Rechner", "Ordner auf anderen Rechnern") + f'<div class="stack">{card}{lst}</div>'

# ---------- b: dialog Rechner hinzufügen ----------
def add_dialog():
    body = f'''<form class="stack" id="machine-add" method="post" action="#">
<div class="field"><label>Woher kommt der Rechner?</label><div class="chips" role="group" aria-label="Woher kommt der Rechner?"><label class="chip on"><input class="sr-only" type="radio" name="src" value="julos" checked><span>Aus JulOS</span></label><label class="chip"><input class="sr-only" type="radio" name="src" value="address"><span>Adresse eingeben</span></label></div></div>
<div class="field"><label for="f-host">Rechner aus JulOS</label><select class="select" id="f-host" name="host"><option>Werkstatt-PC (192.0.2.10)</option><option>Büro-Laptop (192.0.2.11)</option></select></div>
<div class="field"><label for="f-addr">Oder Adresse (zum Beispiel für ein NAS)</label><input class="input" id="f-addr" name="address" type="text" placeholder="192.0.2.20" autocomplete="off"></div>
<div class="field"><label for="f-name">Name</label><input class="input" id="f-name" name="name" type="text" value="Werkstatt-PC"></div>
<div class="fld-pair"><div class="field"><label for="f-port">Port</label><input class="input" id="f-port" name="port" type="number" value="22" inputmode="numeric"></div><div class="field"><label for="f-login">Login</label><input class="input" id="f-login" name="login" type="text" value="pia" autocomplete="off"></div></div>
<div class="field"><label for="f-pw">Passwort</label><input class="input" id="f-pw" name="password" type="password" autocomplete="off" placeholder="Leer lassen, wenn du eine Schlüsseldatei nutzt"><p class="field-hint">Es wird im Tresor von JulOS gespeichert. Ohne Passwort fragt Files bei jedem Öffnen.</p></div>
<div class="field"><label for="f-key">Oder Schlüsseldatei</label><label class="btn" for="f-key">Schlüsseldatei wählen</label><input class="sr-only" id="f-key" name="key" type="file"></div>
</form>'''
    dlg = f'''<div class="sheet-scrim"></div><dialog class="sheet" aria-labelledby="sheet-title" open>
<div class="sheet-head"><h1 class="sheet-title" id="sheet-title">Rechner hinzufügen</h1><a class="btn ghost icon-only" href="#" aria-label="Schließen">{ic("x")}</a></div>
<div class="sheet-body">{body}</div>
<div class="sheet-foot"><div class="sheet-foot-end"><a class="btn ghost" href="#">{ic("x")}<span>Abbrechen</span></a><button class="btn go" type="submit" form="machine-add">{ic("check")}<span>Speichern</span></button></div></div></dialog>'''
    return head("Rechner", "Ordner auf anderen Rechnern") + f'<div class="stack">' + \
        f'<section class="card pad stack"><h2 class="ct">Verbindung zu JulOS</h2><div class="row wrap"><div class="g"><div class="rn">Verbunden als Pia</div></div><span class="badge ok">Verbunden</span></div></section>' + \
        f'<section class="card pad stack"><h2 class="ct">Meine Verbindungen</h2><div class="list lines">{row("monitor","Werkstatt-PC","Aus JulOS · 192.0.2.10 · Port 22 · Login pia",row_menu())}</div></section></div>', dlg

# ---------- explorer pieces ----------
def tabs_slot():
    return f'<div id="fx-tabs-slot"><div class="fx-tabs" role="tablist" aria-label="Tabs"><div class="fx-tab on" role="tab" aria-selected="true">{ic("home")}<span class="fx-tab-name">Start</span><button class="fx-tab-x" type="button" tabindex="-1" aria-label="Tab schließen">{ic("x")}</button></div><button class="btn ghost icon-only fx-tab-add" type="button" aria-label="Neuer Tab">{ic("plus")}</button></div></div>'

def node(label, icon, depth=0, fold=None, current=False):
    f = f'<button type="button" class="fx-fold" tabindex="-1">{ic(fold)}</button>' if fold else '<span class="fx-fold"></span>'
    return f'<div class="fx-node" role="treeitem" style="--d:{depth}"{" aria-current=\"true\"" if current else ""}>{f}{ic(icon)}<span class="fx-node-name">{label}</span></div>'

def tree():
    return ('<nav class="fx-tree" aria-label="Navigation">'
        + node("Start", "home", current=True)
        + node("Favoriten", "star", fold="right")
        + '<div class="fx-tree-h">Orte</div>'
        + node("Meine Dateien", "folder", fold="right") + node("Geteilt", "user", fold="right")
        + '<div class="fx-tree-gap" aria-hidden="true"></div>'
        + node("Geteilte Links", "globe") + node("Papierkorb", "trash")
        + '<div class="fx-tree-h">Computer</div>'
        + node("Server", "monitor", fold="right") + node("NAS", "database", fold="right") + node("Laptop", "monitor", fold="right")
        + '</nav>')

def drive(icon, name, sub, line, bar=None, free=None):
    b = f'<span class="fx-bar-track" role="img"><span class="fx-bar-fill" style="--pct:{bar}%"></span></span><span class="fx-drive-free">{free}</span>' if bar is not None else ''
    l = f'<span class="fx-drive-line">{line}</span>' if line else ''
    return f'<button type="button" class="fx-drive"><span class="fx-drive-top"><span class="fx-ico big">{ic(icon)}</span><span class="fx-drive-t"><span class="fx-drive-n">{name}</span><span class="fx-drive-s">{sub}</span></span></span>{b}{l}</button>'

def start_inner(cards):
    chip = lambda i, n: f'<div class="fx-fav" role="button" tabindex="0"><span class="fx-ico">{ic(i)}</span><span class="fx-fav-t"><span class="fx-fav-n">{n}</span></span></div>'
    return (f'<section class="fx-s-sec"><h2 class="fx-s-h">Orte und Laufwerke</h2><div class="fx-drives">{cards}</div></section>'
            f'<section class="fx-s-sec"><h2 class="fx-s-h">Mehr</h2><div class="fx-favs">{chip("trash","Papierkorb")}{chip("globe","Geteilte Links")}</div></section>')

def explorer(cards, dialog="", with_tree=True):
    def b(i, l, extra=""): return f'<button type="button" class="btn ghost icon-only {extra}" aria-label="{l}" title="{l}">{ic(i)}</button>'
    cmd = (f'<div class="fx-cmd" role="toolbar"><button type="button" class="btn go" title="Neu">{ic("plus")}<span>Neu</span>{ic("down","fx-caret")}</button>'
           f'<button type="button" class="btn" title="Hochladen">{ic("upload")}<span>Hochladen</span></button><span class="fx-cmd-sep"></span>'
           f'{b("scissors","Ausschneiden")}{b("copy","Kopieren")}{b("inbox","Einfügen")}{b("edit","Umbenennen")}{b("trash","Löschen")}<span class="fx-cmd-sep"></span>'
           f'<button type="button" class="btn ghost" title="Sortieren">{ic("sort")}<span>Sortieren</span>{ic("down","fx-caret")}</button><button type="button" class="btn ghost" title="Ansicht">{ic("list")}<span>Ansicht</span>{ic("down","fx-caret")}</button></div>')
    addr = (f'<div class="fx-addrrow"><div class="fx-nav">{b("left","Zurück")}{b("right","Vor")}{b("up","Hoch")}</div>'
            f'<div class="fx-addrbox"><div class="fx-crumbs"><span class="fx-crumb">{ic("home")}Start</span></div>{b("refresh","Aktualisieren","fx-refresh")}</div>'
            f'<label class="fx-search">{ic("search")}<input class="fx-filter" type="search" placeholder="Suchen" disabled></label></div>')
    ptop = (f'<div class="fx-ptop fx-at-start"><button class="btn ghost icon-only fx-pleft" type="button">{ic("left")}</button><div class="fx-ptitle"><span class="fx-pname">Start</span></div>'
            f'<button class="btn ghost icon-only fx-psearch" type="button" aria-label="Suchen">{ic("search")}</button></div>')
    fab = f'<button type="button" class="fx-fab" aria-label="Neu" hidden>{ic("plus")}</button>'
    body = (f'<div class="fx fx-on fx-at-start" id="fx"><div class="fx-view">{cmd}{addr}<div class="fx-body">{tree() if with_tree else ""}'
            f'<div class="fx-main"><div class="fx-start">{start_inner(cards)}</div></div></div></div>{dialog}</div>')
    return body, ptop

CARDS_MACH = (drive("folder", "Meine Dateien", "App-Speicher", "3,2 GB belegt", 8, "11 GiB frei von 12 GiB") + drive("user", "Geteilt", "App-Speicher, geteilt", "12,8 GB belegt", 8, "11 GiB frei von 12 GiB")
              + drive("monitor", "Werkstatt-PC", "Rechner", "") + drive("database", "NAS", "Rechner", ""))

def dlg_password():
    return f'''<div class="sheet-scrim"></div><dialog class="fx-dialog" aria-labelledby="fx-dlg-title" open style="position:fixed;inset:0;margin:auto;z-index:50">
<form method="dialog"><h2 id="fx-dlg-title">Passwort für Werkstatt-PC</h2>
<p class="fx-dlg-text">Dieser Rechner fragt nach einem Passwort. Es gilt nur für dieses eine Öffnen und wird nicht gespeichert.</p>
<label class="fx-dlg-label">Passwort für pia<input class="input" type="password" value="••••••••••" aria-label="Passwort"></label>
<div class="fx-dlg-actions"><button type="button" class="btn ghost">Abbrechen</button><button type="submit" class="btn go">Weiter</button></div></form></dialog>'''

def dlg_hostkey():
    return f'''<div class="sheet-scrim"></div><dialog class="fx-dialog" aria-labelledby="fx-dlg-title" open style="position:fixed;inset:0;margin:auto;z-index:50">
<form method="dialog"><h2 id="fx-dlg-title">Diesem Rechner vertrauen?</h2>
<p class="fx-dlg-text">Werkstatt-PC zeigt seinen Schlüssel zum ersten Mal. Vergleiche den Fingerabdruck mit dem auf dem Rechner, bevor du ihm vertraust.</p>
<dl class="facts"><dt>Art des Schlüssels</dt><dd>ssh-ed25519</dd><dt>Fingerabdruck</dt><dd style="font-family:var(--font-mono,monospace);overflow-wrap:anywhere">SHA256:3rQx0mWvK9tYb7LdE2uHn5PzC1aJf8sGoXiVhR4kTwM</dd></dl>
<div class="fx-dlg-actions"><button type="button" class="btn ghost">Abbrechen</button><button type="submit" class="btn go">Vertrauen</button></div></form></dialog>'''

def explorer_page(cards, dialog, scrim=True):
    body, ptop = explorer(cards, dialog)
    main = f'<div class="stack fx-page"><h1 class="sr-only">Dateien</h1>{body}</div>'
    # the phone's controls stand in the top bar slot (decision 59)
    return shell(main, slot=tabs_slot() + ptop)

# ---------- e: Administration > Frühere Personen ----------
def former():
    def r(idn, size, files, when):
        return (f'<div class="row wrap" tabindex="0"><div class="dot">{ic("folder","ic sm")}</div><div class="g"><div class="rn">Ordner {idn}</div><div class="rm">{size} · {files} Dateien</div></div>'
                f'<div class="row-end"><a class="btn" href="#">{ic("arrows")}<span>Behalten</span></a><a class="btn danger" href="#">{ic("trash")}<span>Löschen</span></a></div></div>')
    rows = r("k7f2q9", "1,4 GB", 212, "02.12.2026") + r("m3x8d1", "86 MB", 19, "18.11.2026") + r("p0c5t4", "5,7 GB", 1.0e3 and "1.348", "30.10.2026")
    return head("Frühere Personen", "Ordner von gelöschten Personen", "#") + f'''<div class="stack"><section class="card pad stack"><h2 class="ct">Übrig gebliebene Ordner</h2>
<p class="muted">Wenn eine Person gelöscht wird, bleibt ihr Ordner „Meine Dateien“ hier liegen, bis du entscheidest. „Behalten“ verschiebt ihn nach Geteilt/Frühere Personen. „Löschen“ entfernt ihn für immer.</p>
<div class="list lines">{rows}</div></section></div>'''

CARDS_V2 = (drive("folder", "Meine Dateien", "App-Speicher", "3,2 GB belegt", 8, "11 GiB frei von 12 GiB")
            + drive("user", "Geteilt", "App-Speicher, geteilt", "12,8 GB belegt", 8, "11 GiB frei von 12 GiB")
            + drive("monitor", "Server", "Rechner aus JulOS · Debian", "0,9 TB belegt", 45, "1,1 TB frei von 2 TB")
            + drive("database", "NAS", "Rechner aus JulOS · Synology", "5,7 TB belegt", 71, "2,3 TB frei von 8 TB")
            + drive("monitor", "Laptop", "Rechner aus JulOS · Windows 11", "Zum Öffnen einmal anmelden"))

def dlg_login():
    return f'''<div class="sheet-scrim"></div><dialog class="fx-dialog" aria-labelledby="fx-dlg-title" open style="position:fixed;inset:0;margin:auto;z-index:50">
<form method="dialog"><h2 id="fx-dlg-title">Bei Laptop anmelden</h2>
<p class="fx-dlg-text">Das brauchst du nur beim ersten Mal.</p>
<label class="fx-dlg-label">Benutzername<input class="input" type="text" value="pia" aria-label="Benutzername"></label>
<label class="fx-dlg-label">Passwort<input class="input" type="password" value="••••••••••" aria-label="Passwort"></label>
<label class="check"><input type="checkbox" checked><span>Anmeldung merken</span></label>
<div class="fx-dlg-actions"><button type="button" class="btn ghost">Abbrechen</button><button type="submit" class="btn go">Anmelden</button></div></form></dialog>'''

def dlg_changed():
    return f'''<div class="sheet-scrim"></div><dialog class="fx-dialog" aria-labelledby="fx-dlg-title" open style="position:fixed;inset:0;margin:auto;z-index:50">
<form method="dialog"><h2 id="fx-dlg-title">Server sieht anders aus als sonst</h2>
<p class="fx-dlg-text">Der Server meldet sich mit einem anderen Ausweis als bisher. Das passiert nach einer Neuinstallation. Wenn du nichts geändert hast, öffne ihn lieber nicht.</p>
<div class="fx-dlg-actions"><button type="button" class="btn ghost">Nicht öffnen</button><button type="submit" class="btn danger">Trotzdem öffnen</button></div></form></dialog>'''

def tree_alone():
    return tree().replace(node("Server", "monitor", fold="right") + node("NAS", "database", fold="right") + node("Laptop", "monitor", fold="right"), node("NAS", "database", fold="right") + node("Rechner hinzufügen", "plus"))

CARDS_ALONE = (drive("folder", "Meine Dateien", "App-Speicher", "3,2 GB belegt", 8, "11 GiB frei von 12 GiB")
               + drive("user", "Geteilt", "App-Speicher, geteilt", "12,8 GB belegt", 8, "11 GiB frei von 12 GiB")
               + drive("database", "NAS", "Rechner · nas.local", "5,7 TB belegt", 71, "2,3 TB frei von 8 TB")
               + drive("plus", "Rechner hinzufügen", "Mit seiner Adresse", ""))

def add_page():
    body = head("Rechner hinzufügen", "Zum Beispiel ein NAS oder ein anderer PC") + '''<div class="stack"><form class="card pad stack" action="#">
<div class="field"><label for="g-addr">Adresse des Rechners</label><input class="input" id="g-addr" name="address" type="text" value="nas.local" autocomplete="off"><p class="field-hint">Den Namen oder die Nummer im Netz, zum Beispiel nas.local oder 192.0.2.20.</p></div>
<div class="field"><label for="g-name">Name in Files</label><input class="input" id="g-name" name="name" type="text" value="NAS"></div>
<p class="muted">Beim ersten Öffnen fragt Files einmal nach Benutzername und Passwort.</p>
<div class="form-actions"><a class="btn ghost" href="#">Abbrechen</a><button class="btn go" type="submit">Hinzufügen</button></div>
</form></div>'''
    return shell(body)

out = {}
out["f1-startseite-rechner"] = page("Startseite: Rechner aus JulOS", explorer_page(CARDS_V2, ""))
out["f2-erstes-oeffnen-anmelden"] = page("Erstes Öffnen: anmelden", explorer_page(CARDS_V2, dlg_login()))
out["f3-ausweis-geaendert"] = page("Selten: Ausweis geändert", explorer_page(CARDS_V2, dlg_changed()))
out["g1-ohne-julos-startseite"] = page("Ohne JulOS: Startseite", explorer_page(CARDS_ALONE, "").replace(tree(), tree_alone()))
out["g2-ohne-julos-hinzufuegen"] = page("Ohne JulOS: Rechner hinzufügen", add_page())
out["e-fruehere-personen"] = page("Verwaltung: Frühere Personen", shell(former(), settings=True))
for k, v in out.items():
    (here / f"{k}.html").write_text(v, encoding="utf-8")
print(len(out), "pages")
