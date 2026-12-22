@echo off
rem Jantar access control v1 - legacy card export (Firebird 2.0 isql).
rem Run on the legacy PC while Firebird is running: paste the last line of this
rem file into a command prompt (cmd.exe), or run this file.
rem It writes F:\cards_output.txt: the line code;rfid, then one line per card:
rem 4-digit card code with leading zeros ; decimal RFID number.
rem Cards with an empty or 0 RFID number are left out.
>"%TEMP%\export_cards.sql" echo SET HEADING OFF;& >>"%TEMP%\export_cards.sql" echo SELECT 'code;rfid' FROM RDB$DATABASE;& >>"%TEMP%\export_cards.sql" echo SELECT CASE WHEN CAST(CODE AS INTEGER) ^< 10 THEN '000' WHEN CAST(CODE AS INTEGER) ^< 100 THEN '00' WHEN CAST(CODE AS INTEGER) ^< 1000 THEN '0' ELSE '' END ^|^| CAST(CODE AS INTEGER) ^|^| ';' ^|^| CAST(CARD AS INTEGER) FROM USERS WHERE CODE IS NOT NULL AND CARD IS NOT NULL AND CAST(CARD AS INTEGER) ^> 0 ORDER BY CAST(CODE AS INTEGER);& "C:\Program Files\Firebird\Firebird_2_0\bin\isql.exe" -user SYSDBA -password masterkey "C:\Program Files\Jantar\TiranData\TIRAN.GDB" -i "%TEMP%\export_cards.sql" -o F:\cards_output.txt
