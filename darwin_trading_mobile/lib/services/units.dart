/// Pieces or kilos, the same rules as the desktop and the API.
/// Pieces are whole numbers; kilos keep 3 decimals (grams).
const String unitPiece = 'piece';
const String unitKilo = 'kilo';

String normalizeUnit(dynamic u) =>
    (u ?? '').toString().trim().toLowerCase() == unitKilo ? unitKilo : unitPiece;

bool isKiloUnit(dynamic u) => normalizeUnit(u) == unitKilo;

/// "12", "2.5", "0.125", "1,250" (at most 3 decimals, no trailing zeros).
String qtyNumber(num q) {
  final r = (q * 1000).round() / 1000;
  var s = r.toStringAsFixed(3);
  if (s.contains('.')) {
    s = s.replaceAll(RegExp(r'0+$'), '');
    if (s.endsWith('.')) s = s.substring(0, s.length - 1);
  }
  final neg = s.startsWith('-');
  if (neg) s = s.substring(1);
  final parts = s.split('.');
  final whole = parts[0].replaceAllMapped(
      RegExp(r'(\d)(?=(\d{3})+$)'), (m) => '${m[1]},');
  return (neg ? '-' : '') + whole + (parts.length > 1 ? '.${parts[1]}' : '');
}

/// "12 pcs", "1 pc", "2.5 kg".
String formatQty(num q, dynamic unit) => isKiloUnit(unit)
    ? '${qtyNumber(q)} kg'
    : '${qtyNumber(q)} ${q == 1 ? 'pc' : 'pcs'}';

/// "kg" or "piece", for "per ..." labels.
String perUnit(dynamic unit) => isKiloUnit(unit) ? 'kg' : 'piece';

/// null when the quantity fits the unit; otherwise what is wrong.
String? qtyProblem(double q, dynamic unit) {
  final kilo = isKiloUnit(unit);
  if (q <= 0) return kilo ? 'The weight must be more than 0 kg.' : 'The quantity must be at least 1.';
  if (q > 999999) return 'The quantity can be at most 999,999.';
  if (kilo) {
    if (((q * 1000).round() - q * 1000).abs() > 1e-6) {
      return 'Weigh to the gram at most: 3 decimals (0.125 kg).';
    }
  } else if (q != q.truncateToDouble()) {
    return 'This item is sold per piece: use a whole number.';
  }
  return null;
}

/// Reads a typed number ("0.5", ".25", "1,250"); null when it is not a number.
double? parseQty(String text) {
  final t = text.trim().replaceAll(',', '');
  if (t.isEmpty) return null;
  return double.tryParse(t);
}
