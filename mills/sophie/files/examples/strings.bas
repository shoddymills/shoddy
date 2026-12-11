10 REM Strings: the functions and comparison
20 A$="SHODDY BASIC"
30 PRINT A$;" has ";LEN(A$);" characters"
40 PRINT LEFT$(A$,6);"|";RIGHT$(A$,5);"|";MID$(A$,3,4);"|";MID$(A$,8)
50 PRINT INSTR(A$,"BASIC");" ";INSTR(A$,"Z");" ";INSTR(A$,"D",5)
60 PRINT STRING$(5,"-=");"|";CHR$(65);ASC("a")
70 PRINT STR$(3.5)+"x";" ";VAL("42abc");" ";VAL("abc");" ";STR$~255
80 PRINT ;"a">"Z";" ";"abc"<"abd";" ";"A"="A";" ";"AB"<"ABC"
90 B$=""
100 FOR I=1 TO 5:B$=B$+CHR$(64+I):NEXT
110 PRINT B$;" ";LEN(B$);" ";EVAL("1+2*3")
120 REPEAT
130 A$=MID$(A$,2)
140 PRINT A$
150 UNTIL LEN(A$)<9
160 C$=STRING$(255,"x")
170 PRINT LEN(C$)
180 C$=C$+"y"
