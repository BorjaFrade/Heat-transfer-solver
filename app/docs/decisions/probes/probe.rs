use truck_stepio::r#in::Table;
fn main(){
 let doc="ISO-10303-21;HEADER;FILE_DESCRIPTION(('test'),'2;1');FILE_NAME('x','',(''),(''),'','','');FILE_SCHEMA(('AUTOMOTIVE_DESIGN'));ENDSEC;DATA;#1=CARTESIAN_POINT('',(0.,0.,0.));#2=(LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.));ENDSEC;END-ISO-10303-21;";
 let table=Table::from_step(doc).unwrap();
 println!("points={} unit dummy={}",table.cartesian_point.len(),table.dummy.contains_key(&2));
}
