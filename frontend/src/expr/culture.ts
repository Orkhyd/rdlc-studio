// Cultures minimales (fr-FR, en-US, en-GB, de-DE) : séparateurs, noms de mois/jours, motifs de date.

export interface Culture {
  name: string;
  dec: string;
  grp: string;
  cur: string;
  curAfter: boolean;
  pctSpace: boolean;
  dateSep: string;
  timeSep: string;
  shortDate: string;
  longDate: string;
  shortTime: string;
  longTime: string;
  months: string[];
  monthsShort: string[];
  days: string[];
  daysShort: string[];
  am: string;
  pm: string;
  /** Premier jour de la semaine (0 = dimanche). */
  firstDay: number;
}

const EN_MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
const EN_MONTHS_S = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const EN_DAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
const EN_DAYS_S = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];

const enUS: Culture = {
  name: 'en-US', dec: '.', grp: ',', cur: '$', curAfter: false, pctSpace: false,
  dateSep: '/', timeSep: ':', shortDate: 'M/d/yyyy', longDate: 'dddd, MMMM d, yyyy', shortTime: 'h:mm tt', longTime: 'h:mm:ss tt',
  months: EN_MONTHS, monthsShort: EN_MONTHS_S, days: EN_DAYS, daysShort: EN_DAYS_S, am: 'AM', pm: 'PM', firstDay: 0,
};

const enGB: Culture = {
  ...enUS, name: 'en-GB', cur: '£', shortDate: 'dd/MM/yyyy', longDate: 'dddd, d MMMM yyyy', shortTime: 'HH:mm', longTime: 'HH:mm:ss', firstDay: 1,
};

const frFR: Culture = {
  name: 'fr-FR', dec: ',', grp: ' ', cur: '€', curAfter: true, pctSpace: true,
  dateSep: '/', timeSep: ':', shortDate: 'dd/MM/yyyy', longDate: 'dddd d MMMM yyyy', shortTime: 'HH:mm', longTime: 'HH:mm:ss',
  months: ['janvier', 'février', 'mars', 'avril', 'mai', 'juin', 'juillet', 'août', 'septembre', 'octobre', 'novembre', 'décembre'],
  monthsShort: ['janv.', 'févr.', 'mars', 'avr.', 'mai', 'juin', 'juil.', 'août', 'sept.', 'oct.', 'nov.', 'déc.'],
  days: ['dimanche', 'lundi', 'mardi', 'mercredi', 'jeudi', 'vendredi', 'samedi'],
  daysShort: ['dim.', 'lun.', 'mar.', 'mer.', 'jeu.', 'ven.', 'sam.'],
  am: '', pm: '', firstDay: 1,
};

const deDE: Culture = {
  name: 'de-DE', dec: ',', grp: '.', cur: '€', curAfter: true, pctSpace: true,
  dateSep: '.', timeSep: ':', shortDate: 'dd.MM.yyyy', longDate: 'dddd, d. MMMM yyyy', shortTime: 'HH:mm', longTime: 'HH:mm:ss',
  months: ['Januar', 'Februar', 'März', 'April', 'Mai', 'Juni', 'Juli', 'August', 'September', 'Oktober', 'November', 'Dezember'],
  monthsShort: ['Jan', 'Feb', 'Mär', 'Apr', 'Mai', 'Jun', 'Jul', 'Aug', 'Sep', 'Okt', 'Nov', 'Dez'],
  days: ['Sonntag', 'Montag', 'Dienstag', 'Mittwoch', 'Donnerstag', 'Freitag', 'Samstag'],
  daysShort: ['So', 'Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa'],
  am: '', pm: '', firstDay: 1,
};

const cache = new Map<string, Culture>();

export function getCulture(name?: string | null): Culture {
  if (!name) return enUS;
  let c = cache.get(name);
  if (c) return c;
  const n = name.toLowerCase();
  if (n === 'en-gb') c = enGB;
  else if (n.startsWith('fr')) c = frFR;
  else if (n.startsWith('de')) c = deDE;
  else c = enUS;
  cache.set(name, c);
  return c;
}
