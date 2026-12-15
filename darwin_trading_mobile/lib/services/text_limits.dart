/// The longest text each kind of box takes. The same numbers as the desktop (Modules/TextLimits.vb)
/// and the phone server (TextLimits.cs): change all three together.
class TextLimits {
  static const productName = 60;
  static const measurement = 30;
  static const barcode = 20;
  static const categoryName = 40;
  static const categoryDescription = 150;
  static const personName = 60;
  static const companyName = 80;
  static const address = 150;
  static const username = 30;
  static const password = 64;
  static const search = 60;
}

/// Null when [text] fits, otherwise a message. Typing stops at the limit by itself; this catches a
/// long name that was saved before the limit.
String? tooLong(String what, String text, int max) {
  final n = text.trim().length;
  return n > max ? '$what can be at most $max characters (now $n).' : null;
}
