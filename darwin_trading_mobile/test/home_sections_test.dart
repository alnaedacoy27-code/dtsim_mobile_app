import 'package:darwin_trading_mobile/services/home_sections.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  test('no delivery permission hides the delivery quick action', () {
    expect(HomeSections.from({}).createDelivery, isFalse);
    expect(HomeSections.from({'products': true, 'dashboard': true}).createDelivery, isFalse);
  });

  test('delivery permission shows the delivery quick action', () {
    expect(HomeSections.from({'delivery': true}).createDelivery, isTrue);
  });
}
