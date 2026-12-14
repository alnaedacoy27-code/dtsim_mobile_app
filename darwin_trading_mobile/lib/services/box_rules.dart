import 'units.dart';

// ---------------------------------------------------------------------------
// Selling a piece item by the whole box at a box price. The same rules and
// messages as BoxRules on the server (Services/BoxAndWeightRules.cs) and the
// desktop (Modules/BoxAndWeightRules.vb). The server checks again before it
// saves; the phone only says early what is wrong. Money is compared in whole
// centavos so a double's rounding never decides.
// ---------------------------------------------------------------------------

/// null when the box size can be saved (or there is none); otherwise what is wrong.
String? boxSizeProblem(double? boxSize, dynamic unit) {
  if (boxSize == null) return null;
  if (isKiloUnit(unit)) return 'Only items sold per piece can be sold by the box.';
  if (boxSize < 2 || boxSize != boxSize.truncateToDouble()) {
    return 'Type how many pieces are in a box as a whole number, at least 2.';
  }
  if (boxSize > 999999) return 'That box size is too large.';
  return null;
}

int _centavos(double pesos) => (pesos * 100).round();

/// The most a box may cost: the same pieces one by one, to the centavo.
double mostABoxMayCost(double boxSize, double piecePrice) =>
    (boxSize.round() * _centavos(piecePrice)) / 100;

/// null when the box price can be saved; otherwise what is wrong.
String? boxPriceProblem(double boxPrice, double boxSize, double piecePrice) {
  if (boxPrice <= 0) return 'Type a box price above zero.';
  if (((boxPrice * 100) - (boxPrice * 100).round()).abs() > 1e-6) {
    return 'Use at most 2 decimals (centavos).';
  }
  if (_centavos(boxPrice) > boxSize.round() * _centavos(piecePrice)) {
    return 'The box price cannot be more than buying the same pieces one by one.';
  }
  return null;
}

/// True when the box costs more than the same pieces one by one (the piece price was lowered later).
bool boxDearerThanPieces(double? boxPrice, double? boxSize, double piecePrice) {
  if (boxPrice == null || boxSize == null) return false;
  return _centavos(boxPrice) > boxSize.round() * _centavos(piecePrice);
}

/// "Box of 50", the label of the box row on the item details.
String boxLabel(double boxSize) => 'Box of ${qtyNumber(boxSize)}';

/// "₱850.00", or "Box price not set". [money] formats an amount without the peso sign.
String boxPriceText(double? boxPrice, String Function(double) money) =>
    boxPrice == null ? 'Box price not set' : '₱${money(boxPrice)}';

/// The warning shown under the box row when the piece price was lowered later.
const String boxDearerWarning = 'Box costs more than its pieces';

/// "That is ₱17.00 a piece." for a typed box price (empty when nothing usable is typed).
String boxPerPieceText(double boxPrice, double boxSize, String Function(double) money) {
  if (boxPrice <= 0 || boxSize <= 0) return '';
  return 'That is ₱${money(boxPrice / boxSize)} a piece.';
}

/// Admins and the Superadmin approve a price change themselves; everyone else needs an Admin's login.
/// (The server reads the role again and decides; this only says whether to show the Admin's login boxes.)
bool approvesOwnPriceChange(String? role) {
  final r = (role ?? '').trim().toLowerCase();
  return r == 'admin' || r == 'superadmin';
}

/// The box size typed in the product form: null when the box is empty (not sold by the box).
double? parseBoxSize(String text) {
  final t = text.trim().replaceAll(',', '');
  if (t.isEmpty) return null;
  return double.tryParse(t);
}

/// True when saving this box size clears the stored box price (it was added, removed or changed).
bool boxPriceWillClear(double? storedSize, double? newSize, double? storedPrice) {
  if (storedPrice == null) return false;
  if ((storedSize == null) != (newSize == null)) return true;
  return storedSize != null && storedSize != newSize;
}
