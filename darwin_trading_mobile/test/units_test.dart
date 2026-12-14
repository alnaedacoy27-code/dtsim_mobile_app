// The same cases as DarwinTradingMobileAPI.Tests/UnitsTests.cs, so the phone, the server and the desktop
// can be compared line by line.
import 'package:darwin_trading_mobile/services/units.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  group('normalizeUnit', () {
    test('reads kilo in any case, defaults to piece', () {
      expect(normalizeUnit(null), 'piece');
      expect(normalizeUnit('KILO'), 'kilo');
      expect(normalizeUnit(' Kilo '), 'kilo');
      expect(normalizeUnit('piece'), 'piece');
      expect(normalizeUnit('box'), 'piece');
    });
  });

  test('isKiloUnit only for kilo', () {
    expect(isKiloUnit('kilo'), isTrue);
    expect(isKiloUnit('piece'), isFalse);
    expect(isKiloUnit(null), isFalse);
  });

  test('qtyNumber', () {
    expect(qtyNumber(1250), '1,250');
    expect(qtyNumber(2.5), '2.5');
    expect(qtyNumber(0.125), '0.125');
    expect(qtyNumber(12), '12');
  });

  test('formatQty', () {
    expect(formatQty(1, 'piece'), '1 pc');
    expect(formatQty(12, 'piece'), '12 pcs');
    expect(formatQty(0.125, 'kilo'), '0.125 kg');
  });

  group('qtyProblem explains what is wrong', () {
    test('zero and negative', () {
      expect(qtyProblem(0, 'piece'), 'The quantity must be at least 1.');
      expect(qtyProblem(-1, 'piece'), 'The quantity must be at least 1.');
      expect(qtyProblem(0, 'kilo'), 'The weight must be more than 0 kg.');
    });
    test('a fraction of a piece', () {
      expect(qtyProblem(1.5, 'piece'), 'This item is sold per piece: use a whole number.');
    });
    test('more than 3 decimals of a kilo', () {
      expect(qtyProblem(0.1234, 'kilo'), 'Weigh to the gram at most: 3 decimals (0.125 kg).');
    });
    test('too many', () {
      expect(qtyProblem(1000000, 'piece'), 'The quantity can be at most 999,999.');
    });
  });

  test('qtyProblem null for valid quantities', () {
    expect(qtyProblem(1, 'piece'), isNull);
    expect(qtyProblem(999999, 'piece'), isNull);
    expect(qtyProblem(0.125, 'kilo'), isNull);
    expect(qtyProblem(2.5, 'kilo'), isNull);
  });

  test('parseQty', () {
    expect(parseQty('0.5'), 0.5);
    expect(parseQty('.25'), 0.25);
    expect(parseQty('1,250'), 1250);
    expect(parseQty(' 5 '), 5);
    expect(parseQty(''), isNull);
    expect(parseQty('abc'), isNull);
  });

  // The same numbers as BoxAndWeightRulesTests on the server and the desktop.
  group('bought by weight', () {
    test('the tubular example', () {
      expect(weightLineCost(72, 60), 4320);
      expect(weightUnitCost(10, 72, 60), 432);
      expect(weightUnitCost(3, 10, 33.33), 111.1);
      expect(weightUnitCost(7, 1, 10), 1.4286);
    });

    test('rounds half away from zero, like the server', () {
      // 0.125 kg × 0.25 = 0.03125 -> 0.03
      expect(weightLineCost(0.125, 0.25), 0.03);
      // 0.5 kg × 0.25 = 0.125 -> 0.13
      expect(weightLineCost(0.5, 0.25), 0.13);
      // 72.125 kg × 60.99 = 4,398.90375 -> 4,398.90
      expect(weightLineCost(72.125, 60.99), 4398.9);
      // 1 kg × 0.01 over 8 pieces = 0.00125 -> 0.0013
      expect(weightUnitCost(8, 1, 0.01), 0.0013);
    });

    test('no pieces costs nothing', () {
      expect(weightUnitCost(0, 72, 60), 0);
    });

    test('problems', () {
      expect(weightProblem(2.5, 72, 60), 'Type the number of pieces received as a whole number.');
      expect(weightProblem(10, 0, 60), 'The weight must be more than 0 kg.');
      expect(weightProblem(10, 72.1234, 60), 'Weigh to the gram at most: 3 decimals (0.125 kg).');
      expect(weightProblem(10, 72, 0), 'Type the price per kilo above zero.');
      expect(weightProblem(10, 72.125, 60), isNull);
    });

    test('price per kilo has at most 2 decimals (the server and PC say the same)', () {
      expect(weightProblem(10, 72, 60.005), 'Use at most 2 decimals (centavos) for the price per kilo.');
      expect(weightProblem(10, 72, 60.99), isNull);
      expect(weightProblem(10, 72, 33.33), isNull);
    });

    test('the live text', () {
      expect(weightCostText(60, 72, 4320, 432),
          '₱60.00 per kg × 72 kg = ₱4,320.00 → ₱432.0000 per piece');
      expect(weightCostText(33.33, 10.5, 349.97, 116.6567),
          '₱33.33 per kg × 10.5 kg = ₱349.97 → ₱116.6567 per piece');
    });
  });

  group('price lock compares like with like', () {
    test('kind', () {
      expect(priceLockKind('kilo'), 'kilo');
      expect(priceLockKind('pack'), 'each');
      expect(priceLockKind('piece'), 'each');
      expect(priceLockKind(null), 'each');
    });
    test('value', () {
      expect(priceLockValue('kilo', 432, 60), 60);
      expect(priceLockValue('pack', 17, 850), 17);
    });
    test('a new line starts by weight only when always bought by weight', () {
      expect(startLockKind(true, false, true), 'kilo');
      expect(startLockKind(true, true, true), 'each');
      expect(startLockKind(true, false, false), 'each');
      expect(startLockKind(false, false, true), 'each');
    });
  });
}
