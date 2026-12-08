10 REM Procedures and functions
20 PROCgreet("Sophie")
30 PRINT "5! = ";FNfact(5)
40 PRINT "fib(10) = ";FNfib(10)
50 X=1:PROClocal:PRINT "Outside X is still ";X
60 M%=0:PROChanoi(3,"A","C","B")
70 PRINT "Moves: ";M%
80 PRINT FNmax(3,9);" ";FNmax(9,3)
90 PROCmissing
100 END
110 DEF PROCgreet(N$)
120 PRINT "Hello, ";N$
130 ENDPROC
140 DEF FNfact(N) IF N<2 THEN =1 ELSE =N*FNfact(N-1)
150 DEF FNfib(N)
160 IF N<2 THEN =N
170 =FNfib(N-1)+FNfib(N-2)
180 DEF PROClocal
190 LOCAL X
200 X=99:PRINT "Inside X is ";X
210 ENDPROC
220 DEF PROChanoi(N,F$,T$,V$)
230 IF N=0 THEN ENDPROC
240 PROChanoi(N-1,F$,V$,T$)
250 PRINT "Move disc ";N;" from ";F$;" to ";T$
260 M%=M%+1
270 PROChanoi(N-1,V$,T$,F$)
280 ENDPROC
290 DEF FNmax(A,B) IF A>B THEN =A ELSE =B
