import 'package:darwin_trading_mobile/services/tls_pin.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  final der = List<int>.generate(64, (i) => i);
  final hex = fingerprintHex(der);

  test('the trusted certificate matches', () {
    expect(fingerprintMatches(der, hex), isTrue);
  });

  test('another certificate does not match', () {
    final other = List<int>.generate(64, (i) => 63 - i);
    expect(fingerprintMatches(other, hex), isFalse);
  });

  test('spaces, colons and lower case in the pin are fine', () {
    final spaced = groupFingerprint(hex).toLowerCase();
    expect(fingerprintMatches(der, spaced), isTrue);
    final colons = RegExp(r'.{2}').allMatches(hex).map((m) => m[0]).join(':');
    expect(fingerprintMatches(der, colons), isTrue);
  });

  test('an empty pin never matches', () {
    expect(fingerprintMatches(der, ''), isFalse);
  });

  test('groups of 4 for reading', () {
    expect(groupFingerprint('ab12cd34ef'), 'AB12 CD34 EF');
  });
}
