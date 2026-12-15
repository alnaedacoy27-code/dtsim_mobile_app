import 'package:flutter_test/flutter_test.dart';
import 'package:darwin_trading_mobile/services/text_limits.dart';

void main() {
  test('a text at the limit is fine, one longer is not', () {
    expect(tooLong('The product name', 'a' * 60, TextLimits.productName), isNull);
    expect(tooLong('The product name', 'a' * 61, TextLimits.productName),
        'The product name can be at most 60 characters (now 61).');
  });

  test('spaces around the text do not count', () {
    expect(tooLong('The measurement', '  ${'a' * 30}  ', TextLimits.measurement), isNull);
  });
}
