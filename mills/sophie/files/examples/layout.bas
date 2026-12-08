10 REM PRINT layout: fields, TAB, SPC and formats
20 PRINT "Item","Qty","Cost"
30 PRINT "Nut",12,0.05
40 PRINT "Bolt",3,1.5
50 PRINT TAB(10);"ten in";TAB(20);"twenty in"
60 PRINT SPC(5);"after five spaces"
70 PRINT "A";"B";"C";'"D"
80 @%=&20209
90 PRINT 3.14159,2,100/3
100 @%=&90A
110 PRINT 1/3;" ";1E9;" ";1234567890;" ";-0.5
120 PRINT ~255;" ";~65535
130 PRINT "COUNT is ";COUNT;" after this text"
140 WIDTH 20
150 PRINT "This line is wrapped at twenty columns by WIDTH"
160 WIDTH 0
170 PRINT TAB(10,24);"TAB(10,24) starts at POS ";POS
180 PRINT TAB(20,24);"on VPOS ";VPOS
