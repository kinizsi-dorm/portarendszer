/* Jantar access control v1 - legacy card export (Firebird 2.0 isql).
   Copy this file to F:\export_cards.sql and run on the legacy PC while Firebird is running:
   isql -user SYSDBA -password masterkey "C:\Program Files\Jantar\TiranData\TIRAN.GDB" -i F:\export_cards.sql -o F:\cards_output.txt
   Output: the line code;rfid, then one line per card:
   4-digit card code with leading zeros ; decimal RFID number. */

SET HEADING OFF;

SELECT 'code;rfid' FROM RDB$DATABASE;

SELECT CASE
         WHEN CAST(CODE AS INTEGER) < 10   THEN '000'
         WHEN CAST(CODE AS INTEGER) < 100  THEN '00'
         WHEN CAST(CODE AS INTEGER) < 1000 THEN '0'
         ELSE ''
       END || CAST(CODE AS INTEGER) || ';' || CAST(CARD AS INTEGER)
FROM USERS
WHERE CODE IS NOT NULL
  AND CARD IS NOT NULL
  AND CAST(CARD AS INTEGER) > 0
ORDER BY CAST(CODE AS INTEGER);
