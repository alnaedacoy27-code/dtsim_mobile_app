import 'package:crypto/crypto.dart';

/// The server's certificate fingerprint: SHA-256 of the certificate, as upper-case hex.
/// Setup.cmd prints the same value on the PC, in groups of 4.
String fingerprintHex(List<int> der) => sha256.convert(der).toString().toUpperCase();

/// "ab12 cd34:EF56" -> "AB12CD34EF56": spaces, colons and letter case do not matter.
String normalizePin(String pin) => pin.replaceAll(RegExp(r'[\s:]'), '').toUpperCase();

/// True only when the certificate is the one this phone was told to trust.
bool fingerprintMatches(List<int> der, String pinHex) {
  final pin = normalizePin(pinHex);
  return pin.isNotEmpty && fingerprintHex(der) == pin;
}

/// "AB12CD34EF56" -> "AB12 CD34 EF56", easier to compare by eye with the PC.
String groupFingerprint(String hex) {
  final s = normalizePin(hex);
  final parts = <String>[];
  for (var i = 0; i < s.length; i += 4) {
    parts.add(s.substring(i, i + 4 > s.length ? s.length : i + 4));
  }
  return parts.join(' ');
}
