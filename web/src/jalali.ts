/**
 * Jalali calendar helpers for inputs.
 * API still receives Gregorian ISO dates (YYYY-MM-DD); the UI only shows and edits Jalali.
 * Conversion follows the common jalaali algorithm (same family as PersianCalendar on the server).
 * Keep fixtures in sync with tests/Arte.Tests/JalaliDateContractTests.cs (e.g. 1404/01/01 → 2025-03-21).
 */

export type JalaliYmd = { year: number; month: number; day: number };

const faLabel = new Intl.DateTimeFormat("fa-IR-u-ca-persian", {
  day: "numeric", month: "long", year: "numeric",
});

function div(a: number, b: number) {
  return Math.trunc(a / b);
}

function jalCal(jy: number) {
  const breaks = [-61, 9, 38, 199, 426, 686, 756, 818, 1111, 1181, 1210, 1635, 2060, 2097, 2192, 2262, 2324, 2394, 2456, 3178];
  const bl = breaks.length;
  const gy = jy + 621;
  let leapJ = -14;
  let jp = breaks[0]!;
  let jump = 0;
  for (let i = 1; i < bl; i++) {
    const jm = breaks[i]!;
    jump = jm - jp;
    if (jy < jm) break;
    leapJ = leapJ + div(jump, 33) * 8 + div((jump % 33), 4);
    jp = jm;
  }
  let n = jy - jp;
  leapJ = leapJ + div(n, 33) * 8 + div((n % 33) + 3, 4);
  if (jump % 33 === 4 && jump - n === 4) leapJ += 1;
  const leapG = div(gy, 4) - div((div(gy, 100) + 1) * 3, 4) - 150;
  const march = 20 + leapJ - leapG;
  if (jump - n < 6) n = n - jump + div(jump + 4, 33) * 33;
  let leap = (((n + 1) % 33) - 1) % 4;
  if (leap === -1) leap = 4;
  return { leap, gy, march };
}

function j2d(jy: number, jm: number, jd: number) {
  const r = jalCal(jy);
  return g2d(r.gy, 3, r.march) + (jm - 1) * 31 - div(jm, 7) * (jm - 7) + jd - 1;
}

function g2d(gy: number, gm: number, gd: number) {
  let d = div((gy + div(gm - 8, 6) + 100100) * 1461, 4)
    + div(153 * ((gm + 9) % 12) + 2, 5)
    + gd - 34840408;
  d = d - div(div(gy + 100100 + div(gm - 8, 6), 100) * 3, 4) + 752;
  return d;
}

function d2g(jdn: number) {
  let j = 4 * jdn + 139361631;
  j = j + div(div(4 * jdn + 183187720, 146097) * 3, 4) * 4 - 3908;
  const i = div((j % 1461), 4) * 5 + 308;
  const gd = div((i % 153), 5) + 1;
  const gm = (div(i, 153) % 12) + 1;
  const gy = div(j, 1461) - 100100 + div(8 - gm, 6);
  return { gy, gm, gd };
}

function d2j(jdn: number): JalaliYmd {
  const { gy } = d2g(jdn);
  let jy = gy - 621;
  const r = jalCal(jy);
  const jdn1f = g2d(gy, 3, r.march);
  let k = jdn - jdn1f;
  if (k >= 0) {
    if (k <= 185) {
      const jm = 1 + div(k, 31);
      const jd = (k % 31) + 1;
      return { year: jy, month: jm, day: jd };
    }
    k -= 186;
  } else {
    jy -= 1;
    k += 179;
    if (r.leap === 1) k += 1;
  }
  const jm = 7 + div(k, 30);
  const jd = (k % 30) + 1;
  return { year: jy, month: jm, day: jd };
}

/** Break a Gregorian ISO day (YYYY-MM-DD) or Date into Jalali Y/M/D. */
export function toJalali(input: Date | string): JalaliYmd {
  if (typeof input === "string" && /^\d{4}-\d{2}-\d{2}$/.test(input)) {
    const [y, m, d] = input.split("-").map(Number) as [number, number, number];
    return d2j(g2d(y, m, d));
  }
  const dt = typeof input === "string" ? new Date(input) : input;
  // Use Tehran civil day for instants (employment / case opened).
  const tehran = new Date(dt.getTime() + 3.5 * 3600_000);
  return d2j(g2d(tehran.getUTCFullYear(), tehran.getUTCMonth() + 1, tehran.getUTCDate()));
}

/** Gregorian YYYY-MM-DD for a Jalali day, or null if invalid. */
export function jalaliToIsoDate(year: number, month: number, day: number): string | null {
  if (year < 1300 || year > 1500 || month < 1 || month > 12 || day < 1) return null;
  const dim = daysInJalaliMonth(year, month);
  if (day > dim) return null;
  const { gy, gm, gd } = d2g(j2d(year, month, day));
  return `${gy}-${String(gm).padStart(2, "0")}-${String(gd).padStart(2, "0")}`;
}

export function daysInJalaliMonth(year: number, month: number): number {
  if (month <= 6) return 31;
  if (month <= 11) return 30;
  return jalCal(year).leap === 1 ? 30 : 29;
}

export function formatJalaliDate(isoOrDate: string | Date): string {
  if (typeof isoOrDate === "string" && /^\d{4}-\d{2}-\d{2}$/.test(isoOrDate)) {
    const j = toJalali(isoOrDate);
    const g = jalaliToIsoDate(j.year, j.month, j.day);
    if (!g) return isoOrDate;
    return faLabel.format(new Date(`${g}T12:00:00+03:30`));
  }
  return faLabel.format(typeof isoOrDate === "string" ? new Date(isoOrDate) : isoOrDate);
}

export const JALALI_MONTHS = [
  "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
  "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند",
];
