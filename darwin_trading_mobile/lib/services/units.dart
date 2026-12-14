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

// ---------------------------------------------------------------------------
// Bought by weight: the supplier charges per kilo, the shop sells by the piece.
// The same results as WeightCost on the server (Services/BoxAndWeightRules.cs)
// and the desktop (Modules/BoxAndWeightRules.vb). Worked out in whole grams and
// centavos so the rounding (half away from zero) is exact, never a double's.
// The price per kilo is in pesos and centavos (2 decimals), as the phone takes it.
// ---------------------------------------------------------------------------

/// What the supplier charges for the whole weight, to the centavo: kilos × price per kilo.
double weightLineCost(double weightKg, double pricePerKg) {
  final grams = (weightKg * 1000).round();
  final centavos = (pricePerKg * 100).round();
  if (grams <= 0 || centavos <= 0) return 0;
  // grams × centavos is in 1/100,000 of a peso; round it to whole centavos
  return ((grams * centavos + 500) ~/ 1000) / 100;
}

/// Cost of one piece: the line cost shared over all the pieces, to 4 decimals.
double weightUnitCost(double pieces, double weightKg, double pricePerKg) {
  final n = pieces.round();
  if (pieces <= 0 || n <= 0) return 0;
  final lineCentavos = (weightLineCost(weightKg, pricePerKg) * 100).round();
  // in 1/10,000 of a peso, rounded half away from zero
  return ((lineCentavos * 100 * 2 + n) ~/ (2 * n)) / 10000;
}

/// null when the numbers can be used; otherwise what is wrong, in the server's words.
String? weightProblem(double pieces, double weightKg, double pricePerKg) {
  if (pieces <= 0 || pieces != pieces.truncateToDouble()) {
    return 'Type the number of pieces received as a whole number.';
  }
  if (weightKg <= 0) return 'The weight must be more than 0 kg.';
  if (((weightKg * 1000).round() - weightKg * 1000).abs() > 1e-6) {
    return 'Weigh to the gram at most: 3 decimals (0.125 kg).';
  }
  if (pricePerKg <= 0) return 'Type the price per kilo above zero.';
  if (((pricePerKg * 100).round() - pricePerKg * 100).abs() > 1e-6) {
    return 'Use at most 2 decimals (centavos) for the price per kilo.';
  }
  return null;
}

/// "kilo" for a line bought by weight, otherwise "each" (piece and pack), like PriceLockRules.Kind.
String priceLockKind(String? costMode) =>
    (costMode ?? '').trim().toLowerCase() == 'kilo' ? 'kilo' : 'each';

/// What the price lock compares, like with like: the price per kilo for a by-weight line,
/// otherwise the cost per piece (PriceLockRules.ComparedValue).
double priceLockValue(String? costMode, double unitCost, double enteredCost) =>
    priceLockKind(costMode) == 'kilo' ? enteredCost : unitCost;

/// How a new delivery line starts (PriceLockRules.StartKind on the desktop): "kilo" (by weight, locked
/// to the last price per kilo) when by weight can be chosen and this supplier only ever sent the item
/// by weight; otherwise "each" (per piece).
String startLockKind(bool weightOffered, bool hasEachPrice, bool hasKiloPrice) =>
    weightOffered && !hasEachPrice && hasKiloPrice ? 'kilo' : 'each';

String _peso(double v, int decimals) {
  final parts = v.toStringAsFixed(decimals).split('.');
  final whole = parts[0].replaceAllMapped(RegExp(r'\B(?=(\d{3})+(?!\d))'), (m) => ',');
  return '₱$whole.${parts[1]}';
}

/// "₱60.00 per kg × 72 kg = ₱4,320.00 → ₱432.0000 per piece".
String weightCostText(double pricePerKg, double weightKg, double lineCost, double unitCost) =>
    '${_peso(pricePerKg, 2)} per kg × ${qtyNumber(weightKg)} kg = ${_peso(lineCost, 2)} → '
    '${_peso(unitCost, 4)} per piece';
