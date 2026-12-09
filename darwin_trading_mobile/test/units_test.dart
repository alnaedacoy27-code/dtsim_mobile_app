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
}
