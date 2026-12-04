using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RdlcStudio.Data;

internal static class Names
{
    /// <summary>Split a field name into lowercase tokens (camel case, underscores, digits kept with letters).</summary>
    public static List<string> Tokens(string name)
    {
        var res = new List<string>();
        var sb = new StringBuilder();
        void Flush() { if (sb.Length > 0) { res.Add(sb.ToString().ToLowerInvariant()); sb.Clear(); } }
        for (int i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (!char.IsLetterOrDigit(c)) { Flush(); continue; }
            if (sb.Length > 0)
            {
                var p = name[i - 1];
                bool boundary =
                    (char.IsUpper(c) && char.IsLower(p)) ||
                    (char.IsUpper(c) && char.IsUpper(p) && i + 1 < name.Length && char.IsLower(name[i + 1])) ||
                    (char.IsDigit(c) != char.IsDigit(p) && char.IsDigit(c) && false);
                if (boundary) Flush();
            }
            sb.Append(c);
        }
        Flush();
        return res;
    }

    public static string Key(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    static readonly Dictionary<string, string> Abbr = new(StringComparer.OrdinalIgnoreCase)
    {
        ["amt"] = "Amount", ["qty"] = "Quantity", ["desc"] = "Description", ["cust"] = "Customer", ["addr"] = "Address",
        ["inv"] = "Invoice", ["hdr"] = "Header", ["shpt"] = "Shipment", ["pct"] = "%", ["incl"] = "Incl.", ["excl"] = "Excl.",
        ["curr"] = "Currency", ["disc"] = "Discount", ["uom"] = "Unit of Measure", ["doc"] = "Document", ["pmt"] = "Payment",
        ["prepmt"] = "Prepayment", ["vend"] = "Vendor", ["purch"] = "Purchase", ["lbl"] = "", ["cap"] = "", ["caption"] = "",
        ["ref"] = "Reference", ["acc"] = "Account", ["bal"] = "Balance", ["dim"] = "Dimension", ["exch"] = "Exchange",
        ["reg"] = "Registration", ["tel"] = "Phone", ["lcy"] = "(LCY)", ["no"] = "No.", ["nos"] = "Nos.", ["info"] = "Info",
        ["cr"] = "Credit", ["memo"] = "Memo", ["whse"] = "Warehouse", ["prod"] = "Production", ["comp"] = "Component",
    };

    static readonly Dictionary<string, string> FrWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["description"] = "Désignation", ["quantity"] = "Quantité", ["amount"] = "Montant", ["unit"] = "Unité", ["price"] = "Prix",
        ["customer"] = "Client", ["vendor"] = "Fournisseur", ["address"] = "Adresse", ["invoice"] = "Facture", ["document"] = "Document",
        ["date"] = "Date", ["due"] = "Échéance", ["posting"] = "Comptabilisation", ["total"] = "Total", ["subtotal"] = "Sous-total",
        ["discount"] = "Remise", ["payment"] = "Paiement", ["terms"] = "Conditions", ["currency"] = "Devise", ["code"] = "Code",
        ["name"] = "Nom", ["phone"] = "Téléphone", ["email"] = "E-mail", ["page"] = "Page", ["item"] = "Article", ["order"] = "Commande",
        ["shipment"] = "Expédition", ["delivery"] = "Livraison", ["balance"] = "Solde", ["vat"] = "TVA", ["tax"] = "Taxe", ["base"] = "Base",
        ["line"] = "Ligne", ["header"] = "En-tête", ["number"] = "Numéro", ["bank"] = "Banque", ["account"] = "Compte",
        ["reference"] = "Référence", ["salesperson"] = "Vendeur", ["credit"] = "Avoir", ["memo"] = "Avoir", ["quote"] = "Devis", ["of"] = "de",
        ["to"] = "à", ["from"] = "de", ["bill"] = "Facturation", ["ship"] = "Livraison", ["sell"] = "Vente", ["incl."] = "TTC", ["excl."] = "HT",
        ["no."] = "N°", ["and"] = "et", ["the"] = "", ["for"] = "pour", ["with"] = "avec", ["external"] = "Externe", ["your"] = "Votre",
        ["our"] = "Notre", ["method"] = "Mode", ["weight"] = "Poids", ["cost"] = "Coût", ["profit"] = "Marge", ["type"] = "Type",
        ["status"] = "Statut", ["start"] = "Début", ["end"] = "Fin", ["location"] = "Magasin", ["comment"] = "Commentaire",
        ["remaining"] = "Restant", ["inventory"] = "Stock", ["posted"] = "Enregistré", ["receipt"] = "Réception", ["return"] = "Retour",
        ["transfer"] = "Transfert", ["contact"] = "Contact", ["country"] = "Pays", ["city"] = "Ville", ["post"] = "Postal", ["home"] = "Accueil",
        ["fax"] = "Fax", ["giro"] = "CCP", ["registration"] = "Immatriculation", ["general"] = "Général", ["legal"] = "Légal", ["note"] = "Note",
        ["text"] = "Texte", ["title"] = "Titre", ["percent"] = "%", ["%"] = "%", ["rate"] = "Taux", ["exchange"] = "Change", ["reminder"] = "Relance",
        ["interest"] = "Intérêts", ["fee"] = "Frais", ["additional"] = "Supplémentaire", ["open"] = "Ouvert", ["entry"] = "Écriture",
        ["ledger"] = "Grand livre", ["debit"] = "Débit", ["credit."] = "Crédit", ["production"] = "Production", ["component"] = "Composant",
        ["warehouse"] = "Entrepôt", ["dimension"] = "Dimension", ["prepayment"] = "Acompte", ["purchase"] = "Achat", ["sales"] = "Ventes",
        ["header."] = "En-tête", ["package"] = "Colis", ["tracking"] = "Suivi", ["serial"] = "Série", ["lot"] = "Lot", ["expiration"] = "Péremption",
    };

    /// <summary>Whole-caption translations for the most common BC captions (keyed by normalized name).</summary>
    static readonly Dictionary<string, (string Fr, string En)> Phrases = new()
    {
        ["no"] = ("N°", "No."), ["itemno"] = ("N° article", "Item No."), ["description"] = ("Désignation", "Description"),
        ["quantity"] = ("Quantité", "Quantity"), ["qty"] = ("Qté", "Qty"), ["unitprice"] = ("Prix unitaire", "Unit Price"),
        ["unitofmeasure"] = ("Unité", "Unit of Measure"), ["uom"] = ("Unité", "Unit"), ["amount"] = ("Montant", "Amount"),
        ["lineamount"] = ("Montant ligne", "Line Amount"), ["vatpct"] = ("% TVA", "VAT %"), ["vat"] = ("TVA", "VAT"),
        ["vatamount"] = ("Montant TVA", "VAT Amount"), ["vatbase"] = ("Base TVA", "VAT Base"), ["vatidentifier"] = ("Identifiant TVA", "VAT Identifier"),
        ["totalexclvat"] = ("Total HT", "Total Excl. VAT"), ["totalinclvat"] = ("Total TTC", "Total Incl. VAT"),
        ["total"] = ("Total", "Total"), ["subtotal"] = ("Sous-total", "Subtotal"), ["discountpct"] = ("% Remise", "Discount %"),
        ["linediscount"] = ("% Remise", "Line Discount %"), ["linediscountpct"] = ("% Remise", "Line Discount %"),
        ["invoicediscount"] = ("Remise facture", "Invoice Discount"), ["page"] = ("Page", "Page"), ["pageno"] = ("Page", "Page"),
        ["phoneno"] = ("Tél.", "Phone No."), ["email"] = ("E-mail", "Email"), ["homepage"] = ("Site web", "Home Page"),
        ["faxno"] = ("Fax", "Fax No."), ["iban"] = ("IBAN", "IBAN"), ["swiftcode"] = ("BIC / SWIFT", "SWIFT Code"), ["swift"] = ("BIC / SWIFT", "SWIFT Code"),
        ["bankname"] = ("Banque", "Bank"), ["bankaccountno"] = ("N° compte bancaire", "Bank Account No."), ["girono"] = ("N° CCP", "Giro No."),
        ["vatregistrationno"] = ("N° TVA", "VAT Registration No."), ["vatregno"] = ("N° TVA", "VAT Reg. No."), ["vatno"] = ("N° TVA", "VAT No."),
        ["documentdate"] = ("Date du document", "Document Date"), ["postingdate"] = ("Date de comptabilisation", "Posting Date"),
        ["duedate"] = ("Date d'échéance", "Due Date"), ["shipmentdate"] = ("Date d'expédition", "Shipment Date"),
        ["orderdate"] = ("Date de commande", "Order Date"), ["paymentterms"] = ("Conditions de paiement", "Payment Terms"),
        ["paymentmethod"] = ("Mode de règlement", "Payment Method"), ["shipmentmethod"] = ("Conditions de livraison", "Shipment Method"),
        ["salesperson"] = ("Vendeur", "Salesperson"), ["yourreference"] = ("Votre référence", "Your Reference"),
        ["externaldocumentno"] = ("N° document externe", "External Document No."), ["currency"] = ("Devise", "Currency"),
        ["currencycode"] = ("Devise", "Currency Code"), ["billtocustomerno"] = ("N° client facturé", "Bill-to Customer No."),
        ["customerno"] = ("N° client", "Customer No."), ["sellto"] = ("Client", "Sell-to"), ["billto"] = ("Facturé à", "Bill-to"),
        ["shipto"] = ("Livré à", "Ship-to"), ["invoiceno"] = ("N° facture", "Invoice No."), ["invoice"] = ("Facture", "Invoice"),
        ["documentno"] = ("N° document", "Document No."), ["documenttitle"] = ("Facture", "Invoice"), ["balance"] = ("Solde", "Balance"),
        ["postingdescription"] = ("Libellé", "Posting Description"), ["comment"] = ("Commentaire", "Comment"), ["type"] = ("Type", "Type"),
        ["unit"] = ("Unité", "Unit"), ["code"] = ("Code", "Code"), ["name"] = ("Nom", "Name"), ["date"] = ("Date", "Date"),
        ["address"] = ("Adresse", "Address"), ["amountinclvat"] = ("Montant TTC", "Amount Incl. VAT"),
        ["amountincludingvat"] = ("Montant TTC", "Amount Including VAT"), ["netamount"] = ("Montant net", "Net Amount"),
        ["itemreferenceno"] = ("Réf. article", "Item Reference No."), ["deliverydate"] = ("Date de livraison", "Delivery Date"),
        ["paymentdiscount"] = ("Escompte", "Payment Discount"), ["pmtdiscount"] = ("Escompte", "Pmt. Discount"),
        ["weight"] = ("Poids", "Weight"), ["location"] = ("Magasin", "Location"), ["reference"] = ("Référence", "Reference"),
        ["tel"] = ("Tél.", "Tel."), ["customer"] = ("Client", "Customer"), ["vendor"] = ("Fournisseur", "Vendor"),
        ["unitcost"] = ("Coût unitaire", "Unit Cost"), ["cost"] = ("Coût", "Cost"), ["price"] = ("Prix", "Price"),
    };

    /// <summary>Strip decoration tokens (lbl/caption/cap) from the end of a name.</summary>
    public static string StripCaptionDecoration(string name)
    {
        var s = name;
        while (true)
        {
            var t = Regex.Replace(s, @"[_]?(Lbl|Label|Caption|Cap|Captionlbl|Txt)$", "", RegexOptions.IgnoreCase);
            if (t == s || t.Length == 0) break;
            s = t;
        }
        return s;
    }

    public static string Humanize(string name, string lang, IEnumerable<string>? dropTokens = null)
    {
        var s = StripCaptionDecoration(name);
        var toks = Tokens(s);
        var drop = dropTokens != null ? new HashSet<string>(dropTokens, StringComparer.OrdinalIgnoreCase) : null;
        // whole-phrase lookup
        var key = Key(string.Concat(toks.Where(t => drop == null || !drop.Contains(t))));
        if (Phrases.TryGetValue(key, out var ph)) return lang == "fr" ? ph.Fr : ph.En;
        var words = new List<string>();
        foreach (var t0 in toks)
        {
            if (drop != null && drop.Contains(t0)) continue;
            var t = t0;
            if (Abbr.TryGetValue(t, out var a)) { if (a.Length == 0) continue; t = a; }
            else t = char.ToUpperInvariant(t[0]) + t.Substring(1);
            if (lang == "fr")
            {
                var key2 = t.ToLowerInvariant();
                if (FrWords.TryGetValue(key2, out var fr)) { if (fr.Length == 0) continue; t = fr; }
            }
            words.Add(t);
        }
        if (words.Count == 0) return name;
        var res = string.Join(" ", words);
        return res;
    }

    public static string GuessLanguage(string text)
    {
        if (string.IsNullOrEmpty(text)) return "en";
        int fr = 0, en = 0;
        foreach (Match m in Regex.Matches(text, @"\b(facture|désignation|designation|quantité|quantite|montant|échéance|echeance|client|fournisseur|devis|commande|livraison|règlement|reglement|tva|ttc|prix|unité|référence|avoir|bon de|conditions|total|date|adresse|n°|société|remise|article|taux|solde)\b", RegexOptions.IgnoreCase))
            fr++;
        foreach (Match m in Regex.Matches(text, @"\b(invoice|description|quantity|amount|due|customer|vendor|quote|order|shipment|payment|vat|price|unit|reference|credit|terms|page|posting|discount|item|total|balance|address|phone)\b", RegexOptions.IgnoreCase))
            en++;
        if (text.IndexOfAny(new[] { 'é', 'è', 'à', 'ç', 'ê', 'É' }) >= 0) fr += 2;
        return fr > en ? "fr" : fr == en && fr > 0 && text.Contains('°') ? "fr" : "en";
    }

    // ---------- number / date formatting by language ----------
    public static readonly NumberFormatInfo FrNfi = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = " ", NegativeSign = "-" };
    public static readonly NumberFormatInfo EnNfi = new() { NumberDecimalSeparator = ".", NumberGroupSeparator = ",", NegativeSign = "-" };

    public static string FormatDecimal(decimal d, string lang, int decimals = 2)
        => d.ToString("#,##0." + new string('0', decimals), lang == "fr" ? FrNfi : EnNfi);

    public static string FormatDate(DateTime d, string lang) => lang == "fr" ? d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : d.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);

    public static uint Hash(string s)
    {
        uint h = 2166136261;
        foreach (var c in s) { h ^= c; h *= 16777619; }
        return h;
    }
}
