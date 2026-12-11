10 REM Indirection: the memory image
20 DIM P 7
30 ?P=65:P?1=66:P?2=13
40 PRINT $P
50 !P=&12345678
60 PRINT ~?P;" ";~P?1;" ";~P?2;" ";~P?3
70 PRINT ~!P
80 $P="HI"
90 PRINT $P;" ";~P?2
100 A%=1234:PRINT !&404
110 PRINT "The program starts at &";~PAGE
120 PRINT "The first line is ";PAGE?1*256+PAGE?2
130 PRINT "Its length byte is ";PAGE?3
140 PRINT "PAGE=";~PAGE;" TOP=";~TOP;" LOMEM=";~LOMEM;" HIMEM=";~HIMEM
150 FOR M=0 TO 7:MODE M:PRINT ;M;":";~HIMEM;" ";:NEXT
160 PRINT
170 PRINT "The ROM byte at &8008 is ";?&8008
180 ?&8000=99:PRINT "A write to the ROM is ignored: ";?&8000
190 PRINT "P, the first variable, is at LOMEM: ";
200 PRINT "link ";~!LOMEM AND &FFFF;" end ";LOMEM?2
210 PRINT "and its value is the five bytes ";
220 FOR I=3 TO 7:PRINT ;~LOMEM?I;" ";:NEXT
230 PRINT
