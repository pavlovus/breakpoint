/** The entry's JSON details as "name: value" pairs; text that is not a JSON object is shown as it is. */
export function detailPairs(details: string): [string, string][] {
  try {
    const parsed: unknown = JSON.parse(details)
    if (typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed)) {
      return Object.entries(parsed)
        .filter(([, value]) => value !== null)
        .map(([name, value]) => [name, typeof value === 'object' ? JSON.stringify(value) : String(value)])
    }
  } catch {
    // Not JSON: fall through.
  }
  return details === '' ? [] : [['details', details]]
}
