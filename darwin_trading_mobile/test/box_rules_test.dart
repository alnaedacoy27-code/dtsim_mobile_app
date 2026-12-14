// Box size and box price: the same cases and messages as BoxRules in
// DarwinTradingMobileAPI.Tests/BoxAndWeightRulesTests.cs and the desktop.
import 'package:darwin_trading_mobile/models/delivery_models.dart';
import 'package:darwin_trading_mobile/models/inventory_models.dart';
import 'package:darwin_trading_mobile/services/box_rules.dart';
import 'package:flutter_test/flutter_test.dart';

String money(double v) => v.toStringAsFixed(2);

void main() {
  test('box size: whole number, at least 2, piece items only', () {
    expect(boxSizeProblem(50, 'piece'), isNull);
    expect(boxSizeProblem(null, 'piece'), isNull);
    expect(boxSizeProblem(1, 'piece'), 'Type how many pieces are in a box as a whole number, at least 2.');
    expect(boxSizeProblem(2.5, 'piece'), isNotNull);
    expect(boxSizeProblem(0, 'piece'), isNotNull);
    expect(boxSizeProblem(50, 'kilo'), 'Only items sold per piece can be sold by the box.');
    expect(boxSizeProblem(1000000, 'piece'), 'That box size is too large.');
  });

  test('box price: above zero, centavos, never more than the pieces one by one', () {
    expect(boxPriceProblem(850, 50, 38), isNull);
    expect(boxPriceProblem(1900, 50, 38), isNull);
    expect(boxPriceProblem(0, 50, 38), 'Type a box price above zero.');
    expect(boxPriceProblem(850.005, 50, 38), 'Use at most 2 decimals (centavos).');
    expect(boxPriceProblem(1900.01, 50, 38),
        'The box price cannot be more than buying the same pieces one by one.');
    // a double's rounding never decides: 50 × 38.10 is exactly 1,905.00
    expect(boxPriceProblem(1905, 50, 38.1), isNull);
    expect(mostABoxMayCost(50, 38.1), 1905);
  });

  test('box dearer than its pieces after the piece price was lowered', () {
    expect(boxDearerThanPieces(850, 50, 16), isTrue);
    expect(boxDearerThanPieces(850, 50, 17), isFalse);
    expect(boxDearerThanPieces(null, 50, 16), isFalse);
    expect(boxDearerThanPieces(850, null, 16), isFalse);
  });

  test('item details wording', () {
    expect(boxLabel(50), 'Box of 50');
    expect(boxPriceText(850, money), '₱850.00');
    expect(boxPriceText(null, money), 'Box price not set');
    expect(boxDearerWarning, 'Box costs more than its pieces');
    expect(boxPerPieceText(850, 50, money), 'That is ₱17.00 a piece.');
    expect(boxPerPieceText(0, 50, money), '');
  });

  test('changing or removing the box size clears a stored box price', () {
    expect(boxPriceWillClear(50, 50, 850), isFalse);
    expect(boxPriceWillClear(50, 24, 850), isTrue);
    expect(boxPriceWillClear(50, null, 850), isTrue);
    expect(boxPriceWillClear(null, 50, 850), isTrue);
    expect(boxPriceWillClear(50, 24, null), isFalse);
  });

  test('box size typed in the product form', () {
    expect(parseBoxSize(''), isNull);
    expect(parseBoxSize(' 50 '), 50);
    expect(parseBoxSize('1,000'), 1000);
    expect(parseBoxSize('abc'), isNull);
  });

  test('Admins and the Superadmin approve their own box price change', () {
    expect(approvesOwnPriceChange('Admin'), isTrue);
    expect(approvesOwnPriceChange('superadmin'), isTrue);
    expect(approvesOwnPriceChange('Cashier'), isFalse);
    expect(approvesOwnPriceChange(null), isFalse);
  });

  test('reads the box size and box price the server sends', () {
    final p = Product.fromJson({
      'id': 1,
      'categoryId': 2,
      'name': 'Rod',
      'sellingPrice': 38,
      'boxSize': 50,
      'boxPrice': 850,
    });
    expect(p.boxSize, 50);
    expect(p.boxPrice, 850);
    final old = Product.fromJson({'id': 1, 'categoryId': 2, 'name': 'Rod'});
    expect(old.boxSize, isNull);
    expect(old.boxPrice, isNull);
  });

  test('a delivery line knows the box size of its item (pack starts there when editing)', () {
    final line = {
      'id': 7,
      'productId': 3,
      'name': 'Rod',
      'qty': 100,
      'costMode': 'piece',
      'packSize': 1,
      'unit': 'piece',
    };
    expect(DeliveryItem.fromJson({...line, 'boxSize': 50}).boxSize, 50);
    expect(DeliveryItem.fromJson(line).boxSize, isNull);
  });
}
