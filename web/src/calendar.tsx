import { useEffect, useState } from "react";
import { JALALI_MONTHS, daysInJalaliMonth, formatJalaliDate, jalaliToIsoDate, toJalali } from "./jalali";
import { BottomSheet, SelectField } from "./sheet";

/** One Persian month calendar for the whole app. Values are Gregorian YYYY-MM-DD (or ""), shown as Jalali only. */

const WEEKDAYS = ["ش", "ی", "د", "س", "چ", "پ", "ج"];
const faNumber = (n: number) => n.toLocaleString("fa-IR", { useGrouping: false });
export const todayIso = () => {
  const t = toJalali(new Date());
  return jalaliToIsoDate(t.year, t.month, t.day)!;
};

export function Calendar({ from, to, onPick, min, max }: {
  from: string; to?: string; onPick: (iso: string) => void; min?: string; max?: string;
}) {
  const today = todayIso();
  const [view, setView] = useState(() => toJalali(from || today));
  const [months, setMonths] = useState(false);
  const { year, month } = view;
  const first = jalaliToIsoDate(year, month, 1)!;
  const offset = (new Date(`${first}T12:00:00Z`).getUTCDay() + 1) % 7; // Saturday first
  const step = (delta: number) => {
    const index = year * 12 + (month - 1) + delta;
    setView({ year: Math.floor(index / 12), month: (index % 12) + 1, day: 1 });
  };

  return (
    <div className="calendar">
      <div className="calendar-head">
        <button type="button" className="icon-button" aria-label={months ? "سال قبل" : "ماه قبل"} onClick={() => step(months ? -12 : -1)}>›</button>
        <button type="button" className="calendar-title" aria-expanded={months} onClick={() => setMonths((x) => !x)}>
          {months ? faNumber(year) : `${JALALI_MONTHS[month - 1]} ${faNumber(year)}`} <span aria-hidden="true">▾</span>
        </button>
        <button type="button" className="icon-button" aria-label={months ? "سال بعد" : "ماه بعد"} onClick={() => step(months ? 12 : 1)}>‹</button>
      </div>
      {months ? (
        <div className="calendar-months">
          {JALALI_MONTHS.map((name, i) => (
            <button type="button" key={name} className={month === i + 1 ? "on" : ""} onClick={() => { setView({ year, month: i + 1, day: 1 }); setMonths(false); }}>{name}</button>
          ))}
        </div>
      ) : (
        <div className="calendar-grid">
          {WEEKDAYS.map((d) => <span key={d} className="calendar-weekday" aria-hidden="true">{d}</span>)}
          {Array.from({ length: offset }, (_, i) => <span key={`x${i}`} />)}
          {Array.from({ length: daysInJalaliMonth(year, month) }, (_, i) => i + 1).map((day) => {
            const iso = jalaliToIsoDate(year, month, day)!;
            const picked = iso === from || iso === to;
            const inside = !!to && iso > from && iso < to;
            return (
              <button type="button" key={day} disabled={(!!min && iso < min) || (!!max && iso > max)}
                className={`font-num${picked ? " on" : ""}${inside ? " inside" : ""}${iso === today ? " today" : ""}`}
                aria-pressed={picked} aria-label={formatJalaliDate(iso)} onClick={() => onPick(iso)}>
                {faNumber(day)}
              </button>
            );
          })}
        </div>
      )}
    </div>
  );
}

/** A field showing the chosen date; tapping it opens the calendar. */
export function JalaliDateField({ value, onChange, allowEmpty = false, emptyLabel = "خالی" }: {
  value: string; onChange: (iso: string) => void; allowEmpty?: boolean; emptyLabel?: string;
}) {
  const [open, setOpen] = useState(false);
  const iso = value.slice(0, 10);
  const choose = (next: string) => { onChange(next); setOpen(false); };
  return (
    <>
      <SelectField label={iso ? formatJalaliDate(iso) : undefined} placeholder={allowEmpty ? emptyLabel : "انتخاب تاریخ"} onOpen={() => setOpen(true)} />
      <BottomSheet open={open} title="انتخاب تاریخ" onClose={() => setOpen(false)}
        footer={<div className="calendar-actions">
          <button type="button" onClick={() => choose(todayIso())}>امروز</button>
          {allowEmpty && iso && <button type="button" onClick={() => choose("")}>{emptyLabel}</button>}
        </div>}>
        {open && <Calendar from={iso} onPick={choose} />}
      </BottomSheet>
    </>
  );
}

/** «از … تا …» in one calendar: first tap is the start, second the end. */
export function JalaliRangeField({ from, to, onChange, max }: {
  from: string; to: string; onChange: (from: string, to: string) => void; max?: string;
}) {
  const [open, setOpen] = useState(false);
  const [start, setStart] = useState(from);
  const [end, setEnd] = useState(to);
  useEffect(() => { if (open) { setStart(from); setEnd(to); } }, [open, from, to]);

  function pick(iso: string) {
    if (!start || end || iso < start) { setStart(iso); setEnd(""); }
    else setEnd(iso);
  }

  return (
    <>
      <SelectField label={`${formatJalaliDate(from)} تا ${formatJalaliDate(to)}`} placeholder="انتخاب بازه" onOpen={() => setOpen(true)} />
      <BottomSheet open={open} title="انتخاب بازه" onClose={() => setOpen(false)}
        footer={<button type="button" className="primary block" onClick={() => { onChange(start, end || start); setOpen(false); }}>نمایش</button>}>
        <p className="calendar-range">
          <span>از <b>{start ? formatJalaliDate(start) : "—"}</b></span>
          <span>تا <b>{end ? formatJalaliDate(end) : "—"}</b></span>
        </p>
        {open && <Calendar from={start} to={end} max={max} onPick={pick} />}
      </BottomSheet>
    </>
  );
}
