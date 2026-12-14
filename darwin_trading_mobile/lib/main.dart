
import 'package:flutter/material.dart';

import 'screens/login_screen.dart';
import 'services/api_service.dart';
import 'services/brand.dart';
import 'services/local_store.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();

  await LocalStore.init();
  await ApiService.init();

  runApp(const DarwinTradingApp());
}

class DarwinTradingApp extends StatelessWidget {
  const DarwinTradingApp({super.key});

  static const Color maroon = Color(0xFF800000); // the desktop's maroon (Theme.Maroon)
  static const Color darkMaroon = Color(0xFF600000);
  static const Color lightMaroon = Color(0xFFFCF2F2);
  static const Color background = Color(0xFFF7F7F8);

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'Darwin Trading',
      debugShowCheckedModeBanner: false,

      theme: ThemeData(
        useMaterial3: true,
        fontFamily: 'Roboto',

        colorScheme: ColorScheme.fromSeed(
          seedColor: maroon,
          primary: maroon,
          onPrimary: Colors.white,
          secondary: darkMaroon,
          surface: Colors.white,
          error: const Color(0xFFB3261E),
        ),

        scaffoldBackgroundColor: background,

        appBarTheme: const AppBarTheme(
          backgroundColor: maroon,
          foregroundColor: Colors.white,
          elevation: 0,
          centerTitle: false,
          titleTextStyle: TextStyle(
            color: Colors.white,
            fontSize: 20,
            fontWeight: FontWeight.bold,
          ),
          iconTheme: IconThemeData(color: Colors.white),
        ),

        inputDecorationTheme: InputDecorationTheme(
          filled: true,
          fillColor: Colors.white,
          contentPadding: const EdgeInsets.symmetric(
            horizontal: 16,
            vertical: 15,
          ),
          border: OutlineInputBorder(
            borderRadius: BorderRadius.circular(Brand.rControl),
            borderSide: const BorderSide(color: Color(0xFFE4E4E8)),
          ),
          enabledBorder: OutlineInputBorder(
            borderRadius: BorderRadius.circular(Brand.rControl),
            borderSide: const BorderSide(color: Color(0xFFE4E4E8)),
          ),
          focusedBorder: OutlineInputBorder(
            borderRadius: BorderRadius.circular(Brand.rControl),
            borderSide: const BorderSide(
              color: maroon,
              width: 1.5,
            ),
          ),
        ),

        cardTheme: CardThemeData(
          color: Colors.white,
          elevation: 0,
          shape: RoundedRectangleBorder(
            borderRadius: BorderRadius.circular(Brand.rCard),
            side: const BorderSide(color: Color(0xFFE9E6E8)),
          ),
        ),

        elevatedButtonTheme: ElevatedButtonThemeData(
          style: ElevatedButton.styleFrom(
            backgroundColor: maroon,
            foregroundColor: Colors.white,
            minimumSize: const Size(double.infinity, 50),
            elevation: 0,
            shape: RoundedRectangleBorder(
              borderRadius: BorderRadius.circular(Brand.rControl),
            ),
            textStyle: const TextStyle(
              fontSize: 15,
              fontWeight: FontWeight.bold,
            ),
          ),
        ),

        // Flutter's own buttons, chips, sheets and dialogs are very round by default; the desktop's are not.
        filledButtonTheme: FilledButtonThemeData(
          style: FilledButton.styleFrom(shape: _controlShape),
        ),
        outlinedButtonTheme: OutlinedButtonThemeData(
          style: OutlinedButton.styleFrom(shape: _controlShape),
        ),
        textButtonTheme: TextButtonThemeData(
          style: TextButton.styleFrom(shape: _controlShape),
        ),
        segmentedButtonTheme: SegmentedButtonThemeData(
          style: SegmentedButton.styleFrom(shape: _controlShape),
        ),
        chipTheme: const ChipThemeData(shape: _tagShape),
        dialogTheme: const DialogThemeData(shape: _cardShape),
        bottomSheetTheme: const BottomSheetThemeData(
          shape: RoundedRectangleBorder(
            borderRadius: BorderRadius.vertical(top: Radius.circular(Brand.rCard)),
          ),
        ),
        popupMenuTheme: const PopupMenuThemeData(shape: _controlShape),
        snackBarTheme: const SnackBarThemeData(shape: _controlShape),

        navigationBarTheme: const NavigationBarThemeData(
          backgroundColor: Colors.white,
          indicatorColor: lightMaroon,
          indicatorShape: _controlShape,
          labelBehavior: NavigationDestinationLabelBehavior.alwaysShow,
        ),

        floatingActionButtonTheme: const FloatingActionButtonThemeData(
          shape: _cardShape,
          backgroundColor: maroon,
          foregroundColor: Colors.white,
        ),
      ),

      home: const LoginScreen(),
    );
  }
}

const _controlShape = RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(Brand.rControl)));
const _cardShape = RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(Brand.rCard)));
const _tagShape = RoundedRectangleBorder(borderRadius: BorderRadius.all(Radius.circular(Brand.rTag)));
