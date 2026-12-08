10 REM Errors: trapped, reported, and one that stops the run
20 ON ERROR GOTO 100
30 PRINT "Dividing..."
40 X=1/0
50 PRINT "never printed"
100 PRINT "Trapped error ";ERR;" at line ";ERL
110 REPORT:PRINT
120 ON ERROR GOTO 200
130 DIM A(3)
140 A(4)=1
200 PRINT "Trapped ";ERR;" again:";:REPORT:PRINT
210 ON ERROR OFF
220 PRINT "Now a word sophie has not got:"
230 MOVE 0,0
240 PRINT "never printed either"
